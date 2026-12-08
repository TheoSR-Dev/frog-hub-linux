using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using FrogHub.Models;
using SkiaSharp;

namespace FrogHub.Services;

/// <summary>
/// Cross-platform application icon loader returning Avalonia <see cref="Bitmap"/> instances:
/// - Windows: direct image files or Win32 PrivateExtractIcons -> PNG -> Avalonia Bitmap.
/// - Linux: direct image files or FreeDesktop .desktop Icon= lookup across icon themes & pixmaps.
/// </summary>
public static class IconExtractor
{
    private static readonly ConcurrentDictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] RasterExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".webp", ".ico"];

    public static Bitmap? ExtractIcon(RadialItem item)
    {
        var cacheKey = $"{item.Name}|{item.IconPath}|{item.Executable}|{item.ProcessName}";
        return Cache.GetOrAdd(cacheKey, _ => LoadIconCore(item));
    }

    public static void ClearCache() => Cache.Clear();

    private static Bitmap? LoadIconCore(RadialItem item)
    {
        // 1. Explicit IconPath (works on all platforms)
        var explicitIcon = ConfigService.ResolvePath(item.IconPath);
        if (!string.IsNullOrWhiteSpace(explicitIcon) && File.Exists(explicitIcon))
        {
            var bmp = TryLoadImageFile(explicitIcon)
                ?? (OperatingSystem.IsWindows() ? TryExtractWindowsExeIcon(explicitIcon) : null);
            if (bmp is not null)
            {
                return bmp;
            }
        }

        if (OperatingSystem.IsWindows())
        {
            var exePath = ResolveWindowsCandidate(item);
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                return TryLoadImageFile(exePath) ?? TryExtractWindowsExeIcon(exePath);
            }

            return null;
        }

        if (OperatingSystem.IsLinux())
        {
            return TryLoadLinuxAppIcon(item);
        }

        return null;
    }

    private static Bitmap? TryLoadImageFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (!RasterExtensions.Contains(ext))
        {
            return null;
        }

        try
        {
            using var fs = File.OpenRead(path);
            return new Bitmap(fs);
        }
        catch
        {
            return null;
        }
    }

    private static string ResolveWindowsCandidate(RadialItem item)
    {
        var exePath = ConfigService.ResolvePath(item.Executable);
        if (string.Equals(item.ProcessName, "Discord", StringComparison.OrdinalIgnoreCase))
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var discordDir = Path.Combine(localAppData, "Discord");
            if (Directory.Exists(discordDir))
            {
                var appExe = Directory.GetDirectories(discordDir, "app-*")
                    .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                    .Select(d => Path.Combine(d, "Discord.exe"))
                    .FirstOrDefault(File.Exists);
                if (!string.IsNullOrEmpty(appExe))
                {
                    return appExe;
                }
            }
        }

        return exePath;
    }

    private static Bitmap? TryExtractWindowsExeIcon(string filePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var icons = new IntPtr[1];
            var ids = new uint[1];
            var extracted = NativeMethods.PrivateExtractIcons(filePath, 0, 64, 64, icons, ids, 1, 0);
            if (extracted == 0 || icons[0] == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                return HIconToAvaloniaBitmap(icons[0]);
            }
            finally
            {
                NativeMethods.DestroyIcon(icons[0]);
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"TryExtractWindowsExeIcon failed for {filePath}", ex);
            return null;
        }
    }

    private static Bitmap? HIconToAvaloniaBitmap(IntPtr hIcon)
    {
        if (!NativeMethods.GetIconInfo(hIcon, out var iconInfo))
        {
            return null;
        }

        try
        {
            if (iconInfo.hbmColor == IntPtr.Zero)
            {
                return null;
            }

            if (NativeMethods.GetObjectBitmap(iconInfo.hbmColor, Marshal.SizeOf<NativeMethods.BITMAP>(), out var bm) == 0)
            {
                return null;
            }

            var w = bm.bmWidth;
            var h = bm.bmHeight;
            if (w <= 0 || h <= 0)
            {
                return null;
            }

            var bmi = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = NativeMethods.BI_RGB
            };

            var pixels = new byte[w * h * 4];
            var screenDc = NativeMethods.GetDC(IntPtr.Zero);
            try
            {
                var lines = NativeMethods.GetDIBits(screenDc, iconInfo.hbmColor, 0, (uint)h, pixels, ref bmi, NativeMethods.DIB_RGB_COLORS);
                if (lines == 0)
                {
                    return null;
                }
            }
            finally
            {
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }

            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            using var skBmp = new SKBitmap(info);
            Marshal.Copy(pixels, 0, skBmp.GetPixels(), pixels.Length);
            using var image = SKImage.FromBitmap(skBmp);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            using var ms = new MemoryStream(data.ToArray());
            return new Bitmap(ms);
        }
        finally
        {
            if (iconInfo.hbmColor != IntPtr.Zero) NativeMethods.DeleteObject(iconInfo.hbmColor);
            if (iconInfo.hbmMask != IntPtr.Zero) NativeMethods.DeleteObject(iconInfo.hbmMask);
        }
    }

    private static Bitmap? TryLoadLinuxAppIcon(RadialItem item)
    {
        var iconName = FindIconNameFromDesktopFiles(item);
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(iconName))
        {
            candidates.Add(iconName);
        }

        var exeName = Path.GetFileNameWithoutExtension(ConfigService.ResolvePath(item.Executable));
        if (!string.IsNullOrWhiteSpace(exeName))
        {
            candidates.Add(exeName);
            candidates.Add(exeName.ToLowerInvariant());
        }

        if (!string.IsNullOrWhiteSpace(item.ProcessName))
        {
            candidates.Add(item.ProcessName.ToLowerInvariant());
        }

        foreach (var cand in candidates.Distinct(StringComparer.Ordinal))
        {
            if (Path.IsPathRooted(cand) && File.Exists(cand))
            {
                var direct = TryLoadImageFile(cand);
                if (direct is not null)
                {
                    return direct;
                }
            }

            var pngPath = ResolveLinuxIconThemePng(cand);
            if (!string.IsNullOrWhiteSpace(pngPath))
            {
                var bmp = TryLoadImageFile(pngPath);
                if (bmp is not null)
                {
                    return bmp;
                }
            }
        }

        return null;
    }

    private static string? FindIconNameFromDesktopFiles(RadialItem item)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appDirs = new[]
        {
            Path.Combine(home, ".local", "share", "applications"),
            "/usr/local/share/applications",
            "/usr/share/applications",
            "/var/lib/flatpak/exports/share/applications",
            Path.Combine(home, ".local", "share", "flatpak", "exports", "share", "applications")
        };

        var exeBase = Path.GetFileName(ConfigService.ResolvePath(item.Executable));
        var keys = new[] { item.Name, item.ProcessName, exeBase }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (keys.Length == 0)
        {
            return null;
        }

        foreach (var dir in appDirs)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            try
            {
                foreach (var desktopFile in Directory.EnumerateFiles(dir, "*.desktop"))
                {
                    var fileBase = Path.GetFileNameWithoutExtension(desktopFile);
                    var filenameMatches = keys.Any(k => fileBase.Contains(k, StringComparison.OrdinalIgnoreCase));
                    if (!filenameMatches)
                    {
                        continue;
                    }

                    foreach (var line in File.ReadLines(desktopFile))
                    {
                        if (line.StartsWith("Icon=", StringComparison.Ordinal))
                        {
                            var val = line["Icon=".Length..].Trim();
                            if (!string.IsNullOrWhiteSpace(val))
                            {
                                return val;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignore unreadable directories.
            }
        }

        return null;
    }

    private static string? ResolveLinuxIconThemePng(string iconName)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sizes = new[] { "64x64", "128x128", "48x48", "256x256", "96x96", "32x32" };
        var themeRoots = new[]
        {
            Path.Combine(home, ".local", "share", "icons", "hicolor"),
            "/usr/share/icons/hicolor",
            "/usr/share/icons/Papirus",
            "/usr/share/icons/breeze",
            "/var/lib/flatpak/exports/share/icons/hicolor"
        };

        foreach (var root in themeRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var size in sizes)
            {
                var p1 = Path.Combine(root, size, "apps", $"{iconName}.png");
                if (File.Exists(p1)) return p1;

                var p2 = Path.Combine(root, "apps", size.Split('x')[0], $"{iconName}.png");
                if (File.Exists(p2)) return p2;
            }
        }

        var pixmap = Path.Combine("/usr/share/pixmaps", $"{iconName}.png");
        return File.Exists(pixmap) ? pixmap : null;
    }
}
