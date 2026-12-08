using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using FrogHub.Models;

namespace FrogHub.Services;

public static class IconExtractor
{
    private static readonly ConcurrentDictionary<string, BitmapSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static BitmapSource? ExtractIcon(RadialItem item)
    {
        var candidate = ResolveCandidatePath(item);
        if (string.IsNullOrEmpty(candidate) || !File.Exists(candidate))
        {
            return null;
        }

        return Cache.GetOrAdd(candidate, ExtractFromFile);
    }

    public static void ClearCache() => Cache.Clear();

    private static BitmapSource? ExtractFromFile(string candidate)
    {
        try
        {
            var icons = new IntPtr[1];
            var ids = new uint[1];
            var extracted = NativeMethods.PrivateExtractIcons(candidate, 0, 64, 64, icons, ids, 1, 0);
            if (extracted > 0 && icons[0] != IntPtr.Zero)
            {
                try
                {
                    var bmp = Imaging.CreateBitmapSourceFromHIcon(
                        icons[0],
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(64, 64));
                    bmp.Freeze();
                    return bmp;
                }
                finally
                {
                    NativeMethods.DestroyIcon(icons[0]);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"PrivateExtractIcons failed for {candidate}", ex);
        }

        try
        {
            using var sysIcon = System.Drawing.Icon.ExtractAssociatedIcon(candidate);
            if (sysIcon is not null)
            {
                var bmp = Imaging.CreateBitmapSourceFromHIcon(
                    sysIcon.Handle,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                bmp.Freeze();
                return bmp;
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"ExtractAssociatedIcon failed for {candidate}", ex);
        }

        return null;
    }

    private static string ResolveCandidatePath(RadialItem item)
    {
        var iconPath = ConfigService.ResolvePath(item.IconPath);
        if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
        {
            return iconPath;
        }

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
}
