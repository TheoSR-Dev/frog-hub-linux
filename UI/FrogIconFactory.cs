using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace FrogHub.UI;

/// <summary>
/// Programmatically generates geometric emerald F.R.O.G. icons for the cross-platform tray and holographic UI.
/// </summary>
public static class FrogIconFactory
{
    public static WindowIcon CreateTrayWindowIcon(int size = 64)
    {
        var pngBytes = RenderFrogPng(size);
        using var ms = new MemoryStream(pngBytes);
        return new WindowIcon(ms);
    }

    public static byte[] RenderFrogPng(int size = 64)
    {
        var info = new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);

        float s = size;

        // Octagonal dark holographic badge
        using (var octPath = new SKPath())
        {
            octPath.MoveTo(s * 0.28f, s * 0.06f);
            octPath.LineTo(s * 0.72f, s * 0.06f);
            octPath.LineTo(s * 0.94f, s * 0.28f);
            octPath.LineTo(s * 0.94f, s * 0.72f);
            octPath.LineTo(s * 0.72f, s * 0.94f);
            octPath.LineTo(s * 0.28f, s * 0.94f);
            octPath.LineTo(s * 0.06f, s * 0.72f);
            octPath.LineTo(s * 0.06f, s * 0.28f);
            octPath.Close();

            using var bgPaint = new SKPaint
            {
                Color = new SKColor(5, 13, 10, 245),
                Style = SKPaintStyle.Fill,
                IsAntialias = true
            };
            using var rimPaint = new SKPaint
            {
                Color = new SKColor(16, 185, 129, 230),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = Math.Max(1.8f, s * 0.055f),
                IsAntialias = true
            };
            canvas.DrawPath(octPath, bgPaint);
            canvas.DrawPath(octPath, rimPaint);
        }

        // Geometric angular frog head silhouette
        using (var headPath = new SKPath())
        {
            headPath.MoveTo(s * 0.20f, s * 0.56f);
            headPath.LineTo(s * 0.26f, s * 0.34f);
            headPath.LineTo(s * 0.38f, s * 0.28f);
            headPath.LineTo(s * 0.45f, s * 0.40f);
            headPath.LineTo(s * 0.55f, s * 0.40f);
            headPath.LineTo(s * 0.62f, s * 0.28f);
            headPath.LineTo(s * 0.74f, s * 0.34f);
            headPath.LineTo(s * 0.80f, s * 0.56f);
            headPath.LineTo(s * 0.68f, s * 0.74f);
            headPath.LineTo(s * 0.32f, s * 0.74f);
            headPath.Close();

            using var headPaint = new SKPaint
            {
                Color = new SKColor(16, 185, 129, 225),
                Style = SKPaintStyle.Fill,
                IsAntialias = true
            };
            canvas.DrawPath(headPath, headPaint);
        }

        // Bright mint visor eyes
        using (var eyePaint = new SKPaint
        {
            Color = new SKColor(167, 243, 208, 255),
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        })
        {
            var ew = s * 0.13f;
            var eh = s * 0.09f;
            canvas.DrawOval(new SKRect(s * 0.28f, s * 0.37f, s * 0.28f + ew, s * 0.37f + eh), eyePaint);
            canvas.DrawOval(new SKRect(s * 0.59f, s * 0.37f, s * 0.59f + ew, s * 0.37f + eh), eyePaint);
        }

        // Tactical visor mouth line
        using (var smilePaint = new SKPaint
        {
            Color = new SKColor(5, 13, 10, 240),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1.4f, s * 0.05f),
            StrokeCap = SKStrokeCap.Round,
            IsAntialias = true
        })
        {
            canvas.DrawLine(s * 0.34f, s * 0.61f, s * 0.66f, s * 0.61f, smilePaint);
        }

        using var img = surface.Snapshot();
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static Control CreateFrogMark(double size = 22)
    {
        var canvas = new Canvas
        {
            Width = size,
            Height = size,
            IsHitTestVisible = false
        };

        var head = new Polygon
        {
            Points = new List<Point>
            {
                new(size * 0.12, size * 0.60),
                new(size * 0.20, size * 0.30),
                new(size * 0.35, size * 0.22),
                new(size * 0.44, size * 0.38),
                new(size * 0.56, size * 0.38),
                new(size * 0.65, size * 0.22),
                new(size * 0.80, size * 0.30),
                new(size * 0.88, size * 0.60),
                new(size * 0.72, size * 0.82),
                new(size * 0.28, size * 0.82)
            },
            Fill = new SolidColorBrush(Color.FromArgb(0x38, 0x10, 0xB9, 0x81)),
            Stroke = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)),
            StrokeThickness = 1.4
        };
        canvas.Children.Add(head);

        var leftEye = new Ellipse
        {
            Width = Math.Max(2.5, size * 0.16),
            Height = Math.Max(2.0, size * 0.11),
            Fill = new SolidColorBrush(Color.FromRgb(0xA7, 0xF3, 0xD0))
        };
        Canvas.SetLeft(leftEye, size * 0.24);
        Canvas.SetTop(leftEye, size * 0.36);
        canvas.Children.Add(leftEye);

        var rightEye = new Ellipse
        {
            Width = Math.Max(2.5, size * 0.16),
            Height = Math.Max(2.0, size * 0.11),
            Fill = new SolidColorBrush(Color.FromRgb(0xA7, 0xF3, 0xD0))
        };
        Canvas.SetLeft(rightEye, size * 0.60);
        Canvas.SetTop(rightEye, size * 0.36);
        canvas.Children.Add(rightEye);

        var mouth = new Line
        {
            StartPoint = new Point(size * 0.34, size * 0.66),
            EndPoint = new Point(size * 0.66, size * 0.66),
            Stroke = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)),
            StrokeThickness = 1.2,
            StrokeLineCap = PenLineCap.Round
        };
        canvas.Children.Add(mouth);

        return canvas;
    }
}
