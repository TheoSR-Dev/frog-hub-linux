using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using FrogHub.Models;
using SkiaSharp;

namespace FrogHub.Services;

/// <summary>
/// Cross-platform screen region capture service for F.R.O.G. Vision:
/// - Windows: Win32 BitBlt + SkiaSharp PNG encoding (paired with CaptureOverlayWindow).
/// - Linux Wayland/KDE: spectacle -b -n -r -o (KDE) or slurp + grim (wlroots).
/// - Linux X11: scrot / ImageMagick import (paired with CaptureOverlayWindow or interactive).
/// </summary>
public static class ScreenCaptureService
{
    public static bool UsesNativeInteractiveRegionPicker =>
        OperatingSystem.IsLinux() &&
        (PlatformProcess.IsWaylandSession ||
         !string.IsNullOrWhiteSpace(PlatformProcess.FindExecutable("spectacle")));

    public static async Task<AttachmentItem?> CaptureInteractiveLinuxAsync()
    {
        var tempPng = Path.Combine(Path.GetTempPath(), $"frog_capture_{Guid.NewGuid():N}.png");
        try
        {
            // 1. KDE Spectacle (native Wayland & X11 region picker)
            var spectacle = PlatformProcess.FindExecutable("spectacle");
            if (!string.IsNullOrWhiteSpace(spectacle))
            {
                var (code, _, _) = await PlatformProcess.RunCommandAsync(
                    spectacle,
                    ["-b", "-n", "-r", "-o", tempPng],
                    timeoutMs: 120_000).ConfigureAwait(false);
                if (code == 0 && File.Exists(tempPng))
                {
                    return BuildImageAttachmentFromPng(tempPng);
                }

                return null;
            }

            // 2. wlroots Wayland: slurp + grim
            var slurp = PlatformProcess.FindExecutable("slurp");
            var grim = PlatformProcess.FindExecutable("grim");
            if (!string.IsNullOrWhiteSpace(slurp) && !string.IsNullOrWhiteSpace(grim))
            {
                var (sCode, geom, _) = await PlatformProcess.RunCommandAsync(slurp, [], timeoutMs: 120_000).ConfigureAwait(false);
                geom = geom.Trim();
                if (sCode == 0 && !string.IsNullOrWhiteSpace(geom))
                {
                    var (gCode, _, _) = await PlatformProcess.RunCommandAsync(grim, ["-g", geom, tempPng], timeoutMs: 10_000).ConfigureAwait(false);
                    if (gCode == 0 && File.Exists(tempPng))
                    {
                        return BuildImageAttachmentFromPng(tempPng);
                    }
                }

                return null;
            }

            // 3. X11 fallback: scrot -s
            var scrot = PlatformProcess.FindExecutable("scrot");
            if (!string.IsNullOrWhiteSpace(scrot))
            {
                var (code, _, _) = await PlatformProcess.RunCommandAsync(scrot, ["-s", tempPng], timeoutMs: 120_000).ConfigureAwait(false);
                if (code == 0 && File.Exists(tempPng))
                {
                    return BuildImageAttachmentFromPng(tempPng);
                }
            }

            return null;
        }
        catch (Exception ex)
        {
            Logger.Error("CaptureInteractiveLinuxAsync failed", ex);
            return null;
        }
        finally
        {
            if (File.Exists(tempPng))
            {
                try { File.Delete(tempPng); } catch { /* ignore */ }
            }
        }
    }

    public static AttachmentItem? CaptureRegion(PixelRect pixelBounds)
    {
        if (pixelBounds.Width < 8 || pixelBounds.Height < 8)
        {
            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            return CaptureRegionWindows(pixelBounds);
        }

        if (OperatingSystem.IsLinux())
        {
            return CaptureRegionLinux(pixelBounds);
        }

        return null;
    }

    private static AttachmentItem? CaptureRegionWindows(PixelRect bounds)
    {
        var w = bounds.Width;
        var h = bounds.Height;
        var screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            return null;
        }

        var memDc = NativeMethods.CreateCompatibleDC(screenDc);
        var hBmp = NativeMethods.CreateCompatibleBitmap(screenDc, w, h);
        var oldBmp = NativeMethods.SelectObject(memDc, hBmp);
        try
        {
            if (!NativeMethods.BitBlt(memDc, 0, 0, w, h, screenDc, bounds.X, bounds.Y, NativeMethods.SRCCOPY))
            {
                return null;
            }

            var bmi = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = NativeMethods.BI_RGB
            };

            var pixels = new byte[w * h * 4];
            if (NativeMethods.GetDIBits(memDc, hBmp, 0, (uint)h, pixels, ref bmi, NativeMethods.DIB_RGB_COLORS) == 0)
            {
                return null;
            }

            // Force opaque alpha channel (BitBlt 32bpp can leave alpha=0 on some displays)
            for (var i = 3; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
            }

            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var skBmp = new SKBitmap(info);
            Marshal.Copy(pixels, 0, skBmp.GetPixels(), pixels.Length);
            using var img = SKImage.FromBitmap(skBmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);

            return new AttachmentItem
            {
                Kind = AttachmentKind.Image,
                DisplayName = $"Capture ({w}x{h})",
                ImagePngBytes = data.ToArray()
            };
        }
        finally
        {
            NativeMethods.SelectObject(memDc, oldBmp);
            NativeMethods.DeleteObject(hBmp);
            NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static AttachmentItem? CaptureRegionLinux(PixelRect bounds)
    {
        var tempPng = Path.Combine(Path.GetTempPath(), $"frog_capture_{Guid.NewGuid():N}.png");
        try
        {
            var grim = PlatformProcess.FindExecutable("grim");
            if (PlatformProcess.IsWaylandSession && !string.IsNullOrWhiteSpace(grim))
            {
                var geom = $"{bounds.X},{bounds.Y} {bounds.Width}x{bounds.Height}";
                var (code, _, _) = PlatformProcess.RunCommand(grim, ["-g", geom, tempPng], timeoutMs: 8000);
                if (code == 0 && File.Exists(tempPng))
                {
                    return BuildImageAttachmentFromPng(tempPng);
                }
            }

            var scrot = PlatformProcess.FindExecutable("scrot");
            if (!string.IsNullOrWhiteSpace(scrot))
            {
                var area = $"{bounds.X},{bounds.Y},{bounds.Width},{bounds.Height}";
                var (code, _, _) = PlatformProcess.RunCommand(scrot, ["-a", area, tempPng], timeoutMs: 8000);
                if (code == 0 && File.Exists(tempPng))
                {
                    return BuildImageAttachmentFromPng(tempPng);
                }
            }

            var importExe = PlatformProcess.FindExecutable("import");
            if (!string.IsNullOrWhiteSpace(importExe))
            {
                var crop = $"{bounds.Width}x{bounds.Height}+{bounds.X}+{bounds.Y}";
                var (code, _, _) = PlatformProcess.RunCommand(importExe, ["-window", "root", "-crop", crop, tempPng], timeoutMs: 8000);
                if (code == 0 && File.Exists(tempPng))
                {
                    return BuildImageAttachmentFromPng(tempPng);
                }
            }

            return null;
        }
        finally
        {
            if (File.Exists(tempPng))
            {
                try { File.Delete(tempPng); } catch { /* ignore */ }
            }
        }
    }

    private static AttachmentItem? BuildImageAttachmentFromPng(string pngPath)
    {
        var bytes = File.ReadAllBytes(pngPath);
        if (bytes.Length == 0)
        {
            return null;
        }

        var label = "Capture";
        try
        {
            using var sk = SKBitmap.Decode(bytes);
            if (sk is not null)
            {
                label = $"Capture ({sk.Width}x{sk.Height})";
            }
        }
        catch
        {
            // Keep generic label.
        }

        return new AttachmentItem
        {
            Kind = AttachmentKind.Image,
            DisplayName = label,
            ImagePngBytes = bytes
        };
    }

    public static Bitmap? ToAvaloniaBitmap(byte[]? pngBytes)
    {
        if (pngBytes is null || pngBytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var ms = new MemoryStream(pngBytes);
            return new Bitmap(ms);
        }
        catch
        {
            return null;
        }
    }
}
