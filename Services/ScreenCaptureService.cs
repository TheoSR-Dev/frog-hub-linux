using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using FrogHub.Models;

namespace FrogHub.Services;

public static class ScreenCaptureService
{
    public static AttachmentItem? CaptureRegion(Int32Rect pixelBounds)
    {
        if (pixelBounds.Width < 8 || pixelBounds.Height < 8)
        {
            return null;
        }

        using var bmp = new Bitmap(pixelBounds.Width, pixelBounds.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(pixelBounds.X, pixelBounds.Y, 0, 0, new System.Drawing.Size(pixelBounds.Width, pixelBounds.Height), CopyPixelOperation.SourceCopy);
        }

        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return new AttachmentItem
        {
            Kind = AttachmentKind.Image,
            DisplayName = $"Capture ({pixelBounds.Width}x{pixelBounds.Height})",
            ImagePngBytes = ms.ToArray()
        };
    }

    public static BitmapSource? ToBitmapSource(byte[]? pngBytes)
    {
        if (pngBytes is null || pngBytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var ms = new MemoryStream(pngBytes);
            var decoder = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            frame.Freeze();
            return frame;
        }
        catch
        {
            return null;
        }
    }
}
