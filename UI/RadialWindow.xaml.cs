using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using FrogHub.Models;
using FrogHub.Services;

using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using WpfImage = System.Windows.Controls.Image;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;

namespace FrogHub.UI;

public partial class RadialWindow : Window
{
    private const double WedgeGapDeg = 2.6;

    private static readonly WpfColor NormalWedgeFill = WpfColor.FromArgb(0xE0, 0x0B, 0x1A, 0x15);
    private static readonly WpfColor NormalWedgeStroke = WpfColor.FromArgb(0x2E, 0x10, 0xB9, 0x81);
    private static readonly WpfColor HoverWedgeFill = WpfColor.FromArgb(0xF5, 0x10, 0x2B, 0x22);

    private static readonly SolidColorBrush NormalLabelBrush = CreateFrozenBrush(0xE0, 0xD1, 0xFA, 0xE5);
    private static readonly SolidColorBrush NormalHubBorderBrush = CreateFrozenBrush(0x66, 0x10, 0xB9, 0x81);
    private static readonly SolidColorBrush CenterHoverBorderBrush = CreateFrozenBrush(0xFF, 0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush CenterWheelNameBrush = CreateFrozenBrush(0xFF, 0xEC, 0xFD, 0xF5);
    private static readonly SolidColorBrush CenterWheelSubBrush = CreateFrozenBrush(0xAA, 0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush CenterHudTitleBrush = CreateFrozenBrush(0xFF, 0x6E, 0xE7, 0xB7);
    private static readonly SolidColorBrush CenterHoverCounterBrush = CreateFrozenBrush(0xAA, 0xA7, 0xF3, 0xD0);

    private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(WpfColor.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private readonly List<WedgeVisual> _wedges = [];
    private List<RadialItem> _items = [];
    private string _wheelName = string.Empty;
    private int _wheelIndex;
    private int _wheelCount = 1;
    private int _hoveredIndex = -1;
    private bool _isCenterHovered;
    private double _centerPhysX;
    private double _centerPhysY;
    private double _scaleX = 1.0;
    private double _scaleY = 1.0;
    private volatile bool _menuVisible;

    private sealed class WedgeVisual
    {
        public required RadialItem Item { get; init; }
        public required Path WedgePath { get; init; }
        public required Path GlowArc { get; init; }
        public required TextBlock Label { get; init; }
        public required WpfColor AccentColor { get; init; }
        public required SolidColorBrush WedgeFillBrush { get; init; }
        public required SolidColorBrush WedgeStrokeBrush { get; init; }
        public required SolidColorBrush AccentBrush { get; init; }
    }

    public int HoveredIndex => _hoveredIndex;

    public RadialItem? HoveredItem =>
        _hoveredIndex >= 0 && _hoveredIndex < _items.Count ? _items[_hoveredIndex] : null;

    public RadialWindow()
    {
        InitializeComponent();
        CenterFrogMarkHost.Content = FrogIconFactory.CreateFrogMark(22);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            exStyle |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW;
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
        }
    }

    public void SetWheel(string wheelName, int wheelIndex, int wheelCount, IReadOnlyList<RadialItem> items)
    {
        _wheelName = wheelName;
        _wheelIndex = wheelIndex;
        _wheelCount = Math.Max(1, wheelCount);
        _items = new List<RadialItem>(items);
        _hoveredIndex = -1;
        _isCenterHovered = false;
        BuildRing();
        UpdateCenterHub();
    }

    public void SwitchWheel(string wheelName, int wheelIndex, int wheelCount, IReadOnlyList<RadialItem> items, int currentPhysX, int currentPhysY)
    {
        SetWheel(wheelName, wheelIndex, wheelCount, items);
        PlaySwitchAnimation();
        UpdatePointer(currentPhysX, currentPhysY);
    }

    public void ShowAt(int physX, int physY)
    {
        if (_items.Count == 0)
        {
            return;
        }

        var pt = new NativeMethods.POINT { x = physX, y = physY };
        var hMonitor = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);

        uint dpiX = 96, dpiY = 96;
        if (hMonitor != IntPtr.Zero && NativeMethods.GetDpiForMonitor(hMonitor, NativeMethods.MDT_EFFECTIVE_DPI, out var dx, out var dy) == 0)
        {
            dpiX = dx;
            dpiY = dy;
        }

        _scaleX = dpiX / 96.0;
        _scaleY = dpiY / 96.0;

        var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        var workLeft = 0;
        var workTop = 0;
        var workRight = (int)Math.Round(SystemParameters.PrimaryScreenWidth * _scaleX);
        var workBottom = (int)Math.Round(SystemParameters.PrimaryScreenHeight * _scaleY);

        if (hMonitor != IntPtr.Zero && NativeMethods.GetMonitorInfo(hMonitor, ref mi))
        {
            workLeft = mi.rcWork.left;
            workTop = mi.rcWork.top;
            workRight = mi.rcWork.right;
            workBottom = mi.rcWork.bottom;
        }

        var widthPx = (int)Math.Round(RadialMath.CanvasSize * _scaleX);
        var heightPx = (int)Math.Round(RadialMath.CanvasSize * _scaleY);
        var (leftPx, topPx) = RadialMath.ComputeClampedTopLeft(physX, physY, widthPx, heightPx, workLeft, workTop, workRight, workBottom);

        _centerPhysX = leftPx + (RadialMath.CenterXY * _scaleX);
        _centerPhysY = topPx + (RadialMath.CenterXY * _scaleY);

        if (!IsLoaded)
        {
            Left = -10000;
            Top = -10000;
            Show();
        }

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            leftPx,
            topPx,
            widthPx,
            heightPx,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);

        _menuVisible = true;
        Visibility = Visibility.Visible;
        ClearHover();
        PlayOpenAnimation();

        if (NativeMethods.GetCursorPos(out var cur))
        {
            UpdatePointer(cur.x, cur.y);
        }
    }

    public void UpdatePointer(int physX, int physY)
    {
        if (!_menuVisible || _items.Count == 0)
        {
            return;
        }

        var centerHit = RadialMath.IsPointInsideCenterHub(physX, physY, _centerPhysX, _centerPhysY, _scaleX, _scaleY);
        var sector = centerHit
            ? -1
            : RadialMath.ComputeHoveredSector(physX, physY, _centerPhysX, _centerPhysY, _scaleX, _scaleY, _items.Count);

        if (sector != _hoveredIndex || centerHit != _isCenterHovered)
        {
            _hoveredIndex = sector;
            _isCenterHovered = centerHit;
            ApplyHoverVisuals();
        }
    }

    public bool IsPointInsideMenuBounds(int physX, int physY) =>
        _menuVisible && RadialMath.IsPointInsideOuterBounds(physX, physY, _centerPhysX, _centerPhysY, _scaleX, _scaleY);

    public bool IsPointOnRing(int physX, int physY) =>
        _menuVisible && RadialMath.IsPointOnRing(physX, physY, _centerPhysX, _centerPhysY, _scaleX, _scaleY);

    public bool IsPointInsideCenterHub(int physX, int physY) =>
        _menuVisible && RadialMath.IsPointInsideCenterHub(physX, physY, _centerPhysX, _centerPhysY, _scaleX, _scaleY);

    public void HideMenu()
    {
        _menuVisible = false;
        _hoveredIndex = -1;
        _isCenterHovered = false;

        var animOpacity = new DoubleAnimation(Opacity, 0.0, TimeSpan.FromMilliseconds(95))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        animOpacity.Completed += (_, _) =>
        {
            if (!_menuVisible)
            {
                Hide();
            }
        };
        BeginAnimation(OpacityProperty, animOpacity);

        var animScale = new DoubleAnimation(RootScale.ScaleX, 0.90, TimeSpan.FromMilliseconds(95))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, animScale);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, animScale);
    }

    private void ClearHover()
    {
        _hoveredIndex = -1;
        _isCenterHovered = false;
        ApplyHoverVisuals();
    }

    private void PlayOpenAnimation()
    {
        BeginAnimation(OpacityProperty, null);
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        Opacity = 0.0;
        RootScale.ScaleX = 0.86;
        RootScale.ScaleY = 0.86;

        var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var pop = new DoubleAnimation(0.86, 1.0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
        };

        BeginAnimation(OpacityProperty, fade);
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    private void PlaySwitchAnimation()
    {
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        RootScale.ScaleX = 0.92;
        RootScale.ScaleY = 0.92;

        var pop = new DoubleAnimation(0.92, 1.0, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    private void BuildRing()
    {
        RingCanvas.Children.Clear();
        _wedges.Clear();

        var count = _items.Count;
        if (count == 0)
        {
            return;
        }

        var step = 360.0 / count;
        var gap = count == 1 ? 0.0 : Math.Min(WedgeGapDeg, step * 0.2);

        for (var i = 0; i < count; i++)
        {
            var item = _items[i];
            var accent = ParseAccent(item.AccentHex);
            var centerAngleDeg = -90.0 + (i * step);
            var startDeg = centerAngleDeg - (step / 2.0) + (gap / 2.0);
            var endDeg = centerAngleDeg + (step / 2.0) - (gap / 2.0);

            var fillBrush = new SolidColorBrush(NormalWedgeFill);
            var strokeBrush = new SolidColorBrush(NormalWedgeStroke);
            var accentBrush = new SolidColorBrush(accent);
            accentBrush.Freeze();

            var wedgePath = new Path
            {
                Data = CreateAnnularSectorGeometry(RadialMath.CenterXY, RadialMath.CenterXY, RadialMath.InnerRadius, RadialMath.OuterRadius, startDeg, endDeg),
                Fill = fillBrush,
                Stroke = strokeBrush,
                StrokeThickness = 1.0
            };

            var glowArc = new Path
            {
                Data = CreateArcGeometry(RadialMath.CenterXY, RadialMath.CenterXY, RadialMath.GlowRadius, startDeg + 1.0, endDeg - 1.0),
                Stroke = accentBrush,
                StrokeThickness = 3.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Opacity = 0.0
            };

            RingCanvas.Children.Add(wedgePath);
            RingCanvas.Children.Add(glowArc);

            var midRad = centerAngleDeg * Math.PI / 180.0;
            var iconR = 96.0;
            var labelR = 123.0;
            var ix = RadialMath.CenterXY + (iconR * Math.Cos(midRad));
            var iy = RadialMath.CenterXY + (iconR * Math.Sin(midRad));
            var lx = RadialMath.CenterXY + (labelR * Math.Cos(midRad));
            var ly = RadialMath.CenterXY + (labelR * Math.Sin(midRad));

            var iconSource = IconExtractor.ExtractIcon(item);
            if (iconSource is not null)
            {
                var img = new WpfImage
                {
                    Source = iconSource,
                    Width = 30,
                    Height = 30,
                    Stretch = Stretch.Uniform
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                Canvas.SetLeft(img, ix - 15);
                Canvas.SetTop(img, iy - 15);
                RingCanvas.Children.Add(img);
            }
            else
            {
                var badge = CreateFallbackBadge(item.Name, accentBrush);
                Canvas.SetLeft(badge, ix - 15);
                Canvas.SetTop(badge, iy - 15);
                RingCanvas.Children.Add(badge);
            }

            var label = new TextBlock
            {
                Text = item.Name,
                Foreground = NormalLabelBrush,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Width = 68
            };
            label.Measure(new WpfSize(68, 24));
            Canvas.SetLeft(label, lx - 34);
            Canvas.SetTop(label, ly - (label.DesiredSize.Height / 2.0));
            RingCanvas.Children.Add(label);

            _wedges.Add(new WedgeVisual
            {
                Item = item,
                WedgePath = wedgePath,
                GlowArc = glowArc,
                Label = label,
                AccentColor = accent,
                WedgeFillBrush = fillBrush,
                WedgeStrokeBrush = strokeBrush,
                AccentBrush = accentBrush
            });
        }
    }

    private void ApplyHoverVisuals()
    {
        for (var i = 0; i < _wedges.Count; i++)
        {
            var w = _wedges[i];
            var isHover = i == _hoveredIndex;
            w.WedgeFillBrush.Color = isHover
                ? BlendAccent(HoverWedgeFill, w.AccentColor, 0.24)
                : NormalWedgeFill;
            w.WedgeStrokeBrush.Color = isHover
                ? WpfColor.FromArgb(0xCC, w.AccentColor.R, w.AccentColor.G, w.AccentColor.B)
                : NormalWedgeStroke;
            w.GlowArc.Opacity = isHover ? 1.0 : 0.0;
            w.Label.Foreground = isHover ? WpfBrushes.White : NormalLabelBrush;
        }

        UpdateCenterHub();
    }

    private void UpdateCenterHub()
    {
        if (_isCenterHovered)
        {
            CenterPrimaryText.Text = "F.R.O.G.";
            CenterPrimaryText.Foreground = CenterHudTitleBrush;
            CenterSecondaryText.Text = "Ouvrir HUD";
            CenterSecondaryText.Foreground = CenterWheelNameBrush;
            CenterHub.BorderBrush = CenterHoverBorderBrush;
            return;
        }

        if (_hoveredIndex >= 0 && _hoveredIndex < _wedges.Count)
        {
            var active = _wedges[_hoveredIndex];
            CenterPrimaryText.Text = active.Item.Name;
            CenterPrimaryText.Foreground = WpfBrushes.White;
            CenterSecondaryText.Text = _wheelCount > 1
                ? $"{_wheelName} · {_hoveredIndex + 1}/{_wedges.Count}"
                : $"{_hoveredIndex + 1}/{_wedges.Count}";
            CenterSecondaryText.Foreground = CenterHoverCounterBrush;
            CenterHub.BorderBrush = active.AccentBrush;
        }
        else
        {
            CenterPrimaryText.Text = _wheelCount > 1 && !string.IsNullOrWhiteSpace(_wheelName)
                ? _wheelName
                : "F.R.O.G.";
            CenterPrimaryText.Foreground = CenterWheelNameBrush;
            CenterSecondaryText.Text = _wheelCount > 1
                ? $"{_wheelIndex + 1}/{_wheelCount} · HUD"
                : "Clic → HUD";
            CenterSecondaryText.Foreground = CenterWheelSubBrush;
            CenterHub.BorderBrush = NormalHubBorderBrush;
        }
    }

    private static Border CreateFallbackBadge(string name, WpfBrush accentBrush)
    {
        var initial = string.IsNullOrWhiteSpace(name) ? "?" : name.Trim()[0].ToString().ToUpperInvariant();
        return new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            Background = accentBrush,
            Child = new TextBlock
            {
                Text = initial,
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = 13,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    private static WpfColor ParseAccent(string hex)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex) && WpfColorConverter.ConvertFromString(hex) is WpfColor c)
            {
                return c;
            }
        }
        catch
        {
            // Ignore malformed color.
        }

        return WpfColor.FromRgb(0x10, 0xB9, 0x81);
    }

    private static WpfColor BlendAccent(WpfColor baseColor, WpfColor accent, double ratio)
    {
        var r = (byte)Math.Clamp((baseColor.R * (1 - ratio)) + (accent.R * ratio), 0, 255);
        var g = (byte)Math.Clamp((baseColor.G * (1 - ratio)) + (accent.G * ratio), 0, 255);
        var b = (byte)Math.Clamp((baseColor.B * (1 - ratio)) + (accent.B * ratio), 0, 255);
        return WpfColor.FromArgb(baseColor.A, r, g, b);
    }

    private static PathGeometry CreateAnnularSectorGeometry(
        double cx,
        double cy,
        double rInner,
        double rOuter,
        double startDeg,
        double endDeg)
    {
        var sweep = endDeg - startDeg;
        if (sweep >= 359.5)
        {
            var g = new GeometryGroup { FillRule = FillRule.EvenOdd };
            g.Children.Add(new EllipseGeometry(new WpfPoint(cx, cy), rOuter, rOuter));
            g.Children.Add(new EllipseGeometry(new WpfPoint(cx, cy), rInner, rInner));
            return PathGeometry.CreateFromGeometry(g);
        }

        var sRad = startDeg * Math.PI / 180.0;
        var eRad = endDeg * Math.PI / 180.0;
        var largeArc = sweep > 180.0;

        var p1 = new WpfPoint(cx + (rOuter * Math.Cos(sRad)), cy + (rOuter * Math.Sin(sRad)));
        var p2 = new WpfPoint(cx + (rOuter * Math.Cos(eRad)), cy + (rOuter * Math.Sin(eRad)));
        var p3 = new WpfPoint(cx + (rInner * Math.Cos(eRad)), cy + (rInner * Math.Sin(eRad)));
        var p4 = new WpfPoint(cx + (rInner * Math.Cos(sRad)), cy + (rInner * Math.Sin(sRad)));

        var fig = new PathFigure { StartPoint = p1, IsClosed = true };
        fig.Segments.Add(new ArcSegment(p2, new WpfSize(rOuter, rOuter), 0, largeArc, SweepDirection.Clockwise, true));
        fig.Segments.Add(new LineSegment(p3, true));
        fig.Segments.Add(new ArcSegment(p4, new WpfSize(rInner, rInner), 0, largeArc, SweepDirection.Counterclockwise, true));

        return new PathGeometry([fig]);
    }

    private static PathGeometry CreateArcGeometry(double cx, double cy, double radius, double startDeg, double endDeg)
    {
        var sweep = endDeg - startDeg;
        if (sweep >= 359.5)
        {
            return PathGeometry.CreateFromGeometry(new EllipseGeometry(new WpfPoint(cx, cy), radius, radius));
        }

        var sRad = startDeg * Math.PI / 180.0;
        var eRad = endDeg * Math.PI / 180.0;
        var p1 = new WpfPoint(cx + (radius * Math.Cos(sRad)), cy + (radius * Math.Sin(sRad)));
        var p2 = new WpfPoint(cx + (radius * Math.Cos(eRad)), cy + (radius * Math.Sin(eRad)));

        var fig = new PathFigure { StartPoint = p1, IsClosed = false };
        fig.Segments.Add(new ArcSegment(p2, new WpfSize(radius, radius), 0, sweep > 180.0, SweepDirection.Clockwise, true));
        return new PathGeometry([fig]);
    }
}
