using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using FrogHub.Services;

using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;
using WpfPolygon = System.Windows.Shapes.Polygon;

namespace FrogHub.UI;

/// <summary>
/// Programmatically generates geometric emerald F.R.O.G. icons for the Windows tray and holographic UI.
/// </summary>
public static class FrogIconFactory
{
    public static Icon CreateTrayIcon(int size = 32)
    {
        using var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(System.Drawing.Color.Transparent);

            float s = size;
            // Octagonal dark holographic badge
            using (var bgBrush = new SolidBrush(System.Drawing.Color.FromArgb(245, 5, 13, 10)))
            using (var rimPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(230, 16, 185, 129), Math.Max(1.4f, s * 0.06f)))
            {
                var oct = new PointF[]
                {
                    new(s * 0.28f, s * 0.06f),
                    new(s * 0.72f, s * 0.06f),
                    new(s * 0.94f, s * 0.28f),
                    new(s * 0.94f, s * 0.72f),
                    new(s * 0.72f, s * 0.94f),
                    new(s * 0.28f, s * 0.94f),
                    new(s * 0.06f, s * 0.72f),
                    new(s * 0.06f, s * 0.28f)
                };
                g.FillPolygon(bgBrush, oct);
                g.DrawPolygon(rimPen, oct);
            }

            // Geometric angular frog head silhouette
            var head = new PointF[]
            {
                new(s * 0.20f, s * 0.56f),
                new(s * 0.26f, s * 0.34f),
                new(s * 0.38f, s * 0.28f),
                new(s * 0.45f, s * 0.40f),
                new(s * 0.55f, s * 0.40f),
                new(s * 0.62f, s * 0.28f),
                new(s * 0.74f, s * 0.34f),
                new(s * 0.80f, s * 0.56f),
                new(s * 0.68f, s * 0.74f),
                new(s * 0.32f, s * 0.74f)
            };
            using (var headBrush = new SolidBrush(System.Drawing.Color.FromArgb(225, 16, 185, 129)))
            {
                g.FillPolygon(headBrush, head);
            }

            // Bright mint visor eyes
            using (var eyeBrush = new SolidBrush(System.Drawing.Color.FromArgb(255, 167, 243, 208)))
            {
                var ew = s * 0.13f;
                var eh = s * 0.09f;
                g.FillEllipse(eyeBrush, s * 0.28f, s * 0.37f, ew, eh);
                g.FillEllipse(eyeBrush, s * 0.59f, s * 0.37f, ew, eh);
            }

            // Tactical visor mouth line
            using (var smilePen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(240, 5, 13, 10), Math.Max(1.2f, s * 0.05f)))
            {
                g.DrawLine(smilePen, s * 0.34f, s * 0.61f, s * 0.66f, s * 0.61f);
            }
        }

        var hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(hIcon);
        }
    }

    public static UIElement CreateFrogMark(double size = 22)
    {
        var canvas = new Canvas
        {
            Width = size,
            Height = size,
            IsHitTestVisible = false
        };

        var headPoints = new PointCollection
        {
            new WpfPoint(size * 0.12, size * 0.60),
            new WpfPoint(size * 0.20, size * 0.30),
            new WpfPoint(size * 0.35, size * 0.22),
            new WpfPoint(size * 0.44, size * 0.38),
            new WpfPoint(size * 0.56, size * 0.38),
            new WpfPoint(size * 0.65, size * 0.22),
            new WpfPoint(size * 0.80, size * 0.30),
            new WpfPoint(size * 0.88, size * 0.60),
            new WpfPoint(size * 0.72, size * 0.82),
            new WpfPoint(size * 0.28, size * 0.82)
        };

        var head = new WpfPolygon
        {
            Points = headPoints,
            Fill = new SolidColorBrush(WpfColor.FromArgb(0x38, 0x10, 0xB9, 0x81)),
            Stroke = new SolidColorBrush(WpfColor.FromRgb(0x34, 0xD3, 0x99)),
            StrokeThickness = 1.4
        };
        canvas.Children.Add(head);

        var leftEye = new Ellipse
        {
            Width = Math.Max(2.5, size * 0.16),
            Height = Math.Max(2.0, size * 0.11),
            Fill = new SolidColorBrush(WpfColor.FromRgb(0xA7, 0xF3, 0xD0))
        };
        Canvas.SetLeft(leftEye, size * 0.24);
        Canvas.SetTop(leftEye, size * 0.36);
        canvas.Children.Add(leftEye);

        var rightEye = new Ellipse
        {
            Width = Math.Max(2.5, size * 0.16),
            Height = Math.Max(2.0, size * 0.11),
            Fill = new SolidColorBrush(WpfColor.FromRgb(0xA7, 0xF3, 0xD0))
        };
        Canvas.SetLeft(rightEye, size * 0.60);
        Canvas.SetTop(rightEye, size * 0.36);
        canvas.Children.Add(rightEye);

        var mouth = new Line
        {
            X1 = size * 0.34,
            Y1 = size * 0.66,
            X2 = size * 0.66,
            Y2 = size * 0.66,
            Stroke = new SolidColorBrush(WpfColor.FromRgb(0x34, 0xD3, 0x99)),
            StrokeThickness = 1.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        canvas.Children.Add(mouth);

        return canvas;
    }
}
