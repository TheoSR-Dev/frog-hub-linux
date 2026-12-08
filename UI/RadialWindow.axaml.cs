using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FrogHub.Models;
using FrogHub.Services;
using PathShape = Avalonia.Controls.Shapes.Path;

namespace FrogHub.UI;

public partial class RadialWindow : Window
{
    private const double WedgeGapDeg = 2.6;

    private static readonly Color NormalWedgeFill = Color.FromArgb(0xE0, 0x0B, 0x1A, 0x15);
    private static readonly Color NormalWedgeStroke = Color.FromArgb(0x2E, 0x10, 0xB9, 0x81);
    private static readonly Color HoverWedgeFill = Color.FromArgb(0xF5, 0x10, 0x2B, 0x22);

    private static readonly SolidColorBrush NormalLabelBrush = new(Color.FromArgb(0xE0, 0xD1, 0xFA, 0xE5));
    private static readonly SolidColorBrush NormalHubBorderBrush = new(Color.FromArgb(0x66, 0x10, 0xB9, 0x81));
    private static readonly SolidColorBrush CenterHoverBorderBrush = new(Color.FromArgb(0xFF, 0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush CenterWheelNameBrush = new(Color.FromArgb(0xFF, 0xEC, 0xFD, 0xF5));
    private static readonly SolidColorBrush CenterWheelSubBrush = new(Color.FromArgb(0xAA, 0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush CenterHudTitleBrush = new(Color.FromArgb(0xFF, 0x6E, 0xE7, 0xB7));
    private static readonly SolidColorBrush CenterHoverCounterBrush = new(Color.FromArgb(0xAA, 0xA7, 0xF3, 0xD0));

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
    private bool _allowExit;
    private DateTime _shownAtUtc = DateTime.MinValue;

    private sealed class WedgeVisual
    {
        public required RadialItem Item { get; init; }
        public required PathShape WedgePath { get; init; }
        public required PathShape GlowArc { get; init; }
        public required TextBlock Label { get; init; }
        public required Color AccentColor { get; init; }
        public required SolidColorBrush WedgeFillBrush { get; init; }
        public required SolidColorBrush WedgeStrokeBrush { get; init; }
        public required SolidColorBrush AccentBrush { get; init; }
    }

    public int HoveredIndex => _hoveredIndex;

    public RadialItem? HoveredItem =>
        _hoveredIndex >= 0 && _hoveredIndex < _items.Count ? _items[_hoveredIndex] : null;

    // Direct Avalonia interaction events (used on Linux Wayland/X11 and direct UI activation)
    public event Action<RadialItem>? DirectItemClicked;
    public event Action? DirectCenterHubClicked;
    public event Action<int>? DirectWheelCycleRequested;
    public event Action? DirectDismissRequested;

    public RadialWindow()
    {
        InitializeComponent();
        CenterFrogMarkHost.Content = FrogIconFactory.CreateFrogMark(22);

        if (OperatingSystem.IsWindows())
        {
            ShowActivated = false;
        }

        Opened += (_, _) => ApplyWindowsExStyle();
        Deactivated += (_, _) =>
        {
            if (!OperatingSystem.IsWindows() && _menuVisible && (DateTime.UtcNow - _shownAtUtc).TotalMilliseconds >= 350)
            {
                DirectDismissRequested?.Invoke();
            }
        };
        Closing += (_, e) =>
        {
            if (!_allowExit)
            {
                e.Cancel = true;
                HideMenu();
            }
        };
    }

    public void PrepareForExit() => _allowExit = true;

    private void ApplyWindowsExStyle()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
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
        if (OperatingSystem.IsWindows())
        {
            UpdatePointer(currentPhysX, currentPhysY);
        }
    }

    public void ShowAt(int physX, int physY)
    {
        if (_items.Count == 0)
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            ShowAtWindows(physX, physY);
        }
        else
        {
            ShowAtLinux(physX, physY);
        }
    }

    public void ShowCenteredOnPrimaryScreen()
    {
        if (_items.Count == 0)
        {
            return;
        }

        var screen = Screens.Primary ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
        if (screen is not null)
        {
            var cx = screen.WorkingArea.X + (screen.WorkingArea.Width / 2);
            var cy = screen.WorkingArea.Y + (screen.WorkingArea.Height / 2);
            ShowAt(cx, cy);
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            _menuVisible = true;
            ClearHover();
            Show();
            Activate();
        }
    }

    private void ShowAtWindows(int physX, int physY)
    {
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
        var workRight = 1920;
        var workBottom = 1080;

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

        if (!IsVisible)
        {
            Position = new PixelPoint(leftPx, topPx);
            Show();
        }

        var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_TOPMOST,
                leftPx,
                topPx,
                widthPx,
                heightPx,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }

        _menuVisible = true;
        Opacity = 1.0;
        ClearHover();

        if (NativeMethods.GetCursorPos(out var cur))
        {
            UpdatePointer(cur.x, cur.y);
        }
    }

    private void ShowAtLinux(int physX, int physY)
    {
        var screen = Screens.ScreenFromPoint(new PixelPoint(physX, physY))
            ?? Screens.Primary
            ?? (Screens.All.Count > 0 ? Screens.All[0] : null);

        var scale = screen?.Scaling ?? (RenderScaling > 0 ? RenderScaling : 1.0);
        _scaleX = scale;
        _scaleY = scale;

        if (screen is not null)
        {
            var work = screen.WorkingArea;
            var widthPx = (int)Math.Round(RadialMath.CanvasSize * scale);
            var heightPx = (int)Math.Round(RadialMath.CanvasSize * scale);
            var (leftPx, topPx) = RadialMath.ComputeClampedTopLeft(
                physX, physY, widthPx, heightPx, work.X, work.Y, work.Right, work.Bottom);

            _centerPhysX = leftPx + (RadialMath.CenterXY * scale);
            _centerPhysY = topPx + (RadialMath.CenterXY * scale);
            Position = new PixelPoint(leftPx, topPx);
        }

        _shownAtUtc = DateTime.UtcNow;
        _menuVisible = true;
        Opacity = 1.0;
        ClearHover();
        Show();
        Activate();
        Focus();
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

        UpdateHoverState(sector, centerHit);
    }

    private void UpdatePointerLocal(Point localDip)
    {
        if (!_menuVisible || _items.Count == 0)
        {
            return;
        }

        var px = (int)Math.Round(localDip.X);
        var py = (int)Math.Round(localDip.Y);
        var centerHit = RadialMath.IsPointInsideCenterHub(px, py, RadialMath.CenterXY, RadialMath.CenterXY, 1.0, 1.0);
        var sector = centerHit
            ? -1
            : RadialMath.ComputeHoveredSector(px, py, RadialMath.CenterXY, RadialMath.CenterXY, 1.0, 1.0, _items.Count);

        UpdateHoverState(sector, centerHit);
    }

    private void UpdateHoverState(int sector, bool centerHit)
    {
        if (sector != _hoveredIndex || centerHit != _isCenterHovered)
        {
            _hoveredIndex = sector;
            _isCenterHovered = centerHit;
            ApplyHoverVisuals();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!OperatingSystem.IsWindows())
        {
            UpdatePointerLocal(e.GetPosition(RootGrid));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var props = e.GetCurrentPoint(RootGrid).Properties;
        var pos = e.GetPosition(RootGrid);

        if (props.IsRightButtonPressed)
        {
            DirectDismissRequested?.Invoke();
            return;
        }

        if (props.IsMiddleButtonPressed)
        {
            if (_wheelCount > 1)
            {
                DirectWheelCycleRequested?.Invoke(1);
            }
            else
            {
                DirectDismissRequested?.Invoke();
            }
            return;
        }

        if (props.IsLeftButtonPressed)
        {
            UpdatePointerLocal(pos);
            if (_isCenterHovered)
            {
                DirectCenterHubClicked?.Invoke();
                return;
            }

            var px = (int)Math.Round(pos.X);
            var py = (int)Math.Round(pos.Y);
            if (RadialMath.IsPointOnRing(px, py, RadialMath.CenterXY, RadialMath.CenterXY, 1.0, 1.0) &&
                HoveredItem is { } item)
            {
                DirectItemClicked?.Invoke(item);
                return;
            }

            DirectDismissRequested?.Invoke();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!OperatingSystem.IsWindows() && _wheelCount > 1 && Math.Abs(e.Delta.Y) > 0.01)
        {
            var step = e.Delta.Y > 0 ? -1 : 1;
            DirectWheelCycleRequested?.Invoke(step);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DirectDismissRequested?.Invoke();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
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
        Hide();
    }

    private void ClearHover()
    {
        _hoveredIndex = -1;
        _isCenterHovered = false;
        ApplyHoverVisuals();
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

            var wedgePath = new PathShape
            {
                Data = CreateAnnularSectorGeometry(RadialMath.CenterXY, RadialMath.CenterXY, RadialMath.InnerRadius, RadialMath.OuterRadius, startDeg, endDeg),
                Fill = fillBrush,
                Stroke = strokeBrush,
                StrokeThickness = 1.0
            };

            var glowArc = new PathShape
            {
                Data = CreateArcGeometry(RadialMath.CenterXY, RadialMath.CenterXY, RadialMath.GlowRadius, startDeg + 1.0, endDeg - 1.0),
                Stroke = accentBrush,
                StrokeThickness = 3.2,
                StrokeLineCap = PenLineCap.Round,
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
                var img = new Image
                {
                    Source = iconSource,
                    Width = 30,
                    Height = 30,
                    Stretch = Stretch.Uniform
                };
                RenderOptions.SetBitmapInterpolationMode(img, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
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
                FontSize = 10.5,
                FontWeight = FontWeight.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Width = 68
            };
            label.Measure(new Size(68, 24));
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
                ? Color.FromArgb(0xCC, w.AccentColor.R, w.AccentColor.G, w.AccentColor.B)
                : NormalWedgeStroke;
            w.GlowArc.Opacity = isHover ? 1.0 : 0.0;
            w.Label.Foreground = isHover ? Brushes.White : NormalLabelBrush;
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
            CenterPrimaryText.Foreground = Brushes.White;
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

    private static Border CreateFallbackBadge(string name, IBrush accentBrush)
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
                Foreground = Brushes.White,
                FontWeight = FontWeight.Bold,
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    private static Color ParseAccent(string hex)
    {
        if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var parsed))
        {
            return parsed;
        }

        return Color.FromRgb(0x10, 0xB9, 0x81);
    }

    private static Color BlendAccent(Color baseColor, Color accent, double ratio)
    {
        var r = (byte)Math.Clamp((baseColor.R * (1 - ratio)) + (accent.R * ratio), 0, 255);
        var g = (byte)Math.Clamp((baseColor.G * (1 - ratio)) + (accent.G * ratio), 0, 255);
        var b = (byte)Math.Clamp((baseColor.B * (1 - ratio)) + (accent.B * ratio), 0, 255);
        return Color.FromArgb(baseColor.A, r, g, b);
    }

    private static Geometry CreateAnnularSectorGeometry(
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
            g.Children.Add(new EllipseGeometry(new Rect(cx - rOuter, cy - rOuter, rOuter * 2, rOuter * 2)));
            g.Children.Add(new EllipseGeometry(new Rect(cx - rInner, cy - rInner, rInner * 2, rInner * 2)));
            return g;
        }

        var sRad = startDeg * Math.PI / 180.0;
        var eRad = endDeg * Math.PI / 180.0;
        var largeArc = sweep > 180.0;

        var p1 = new Point(cx + (rOuter * Math.Cos(sRad)), cy + (rOuter * Math.Sin(sRad)));
        var p2 = new Point(cx + (rOuter * Math.Cos(eRad)), cy + (rOuter * Math.Sin(eRad)));
        var p3 = new Point(cx + (rInner * Math.Cos(eRad)), cy + (rInner * Math.Sin(eRad)));
        var p4 = new Point(cx + (rInner * Math.Cos(sRad)), cy + (rInner * Math.Sin(sRad)));

        var fig = new PathFigure { StartPoint = p1, IsClosed = true, IsFilled = true };
        fig.Segments!.Add(new ArcSegment { Point = p2, Size = new Size(rOuter, rOuter), IsLargeArc = largeArc, SweepDirection = SweepDirection.Clockwise });
        fig.Segments.Add(new LineSegment { Point = p3 });
        fig.Segments.Add(new ArcSegment { Point = p4, Size = new Size(rInner, rInner), IsLargeArc = largeArc, SweepDirection = SweepDirection.CounterClockwise });

        var pg = new PathGeometry();
        pg.Figures!.Add(fig);
        return pg;
    }

    private static Geometry CreateArcGeometry(double cx, double cy, double radius, double startDeg, double endDeg)
    {
        var sweep = endDeg - startDeg;
        if (sweep >= 359.5)
        {
            return new EllipseGeometry(new Rect(cx - radius, cy - radius, radius * 2, radius * 2));
        }

        var sRad = startDeg * Math.PI / 180.0;
        var eRad = endDeg * Math.PI / 180.0;
        var p1 = new Point(cx + (radius * Math.Cos(sRad)), cy + (radius * Math.Sin(sRad)));
        var p2 = new Point(cx + (radius * Math.Cos(eRad)), cy + (radius * Math.Sin(eRad)));

        var fig = new PathFigure { StartPoint = p1, IsClosed = false, IsFilled = false };
        fig.Segments!.Add(new ArcSegment { Point = p2, Size = new Size(radius, radius), IsLargeArc = sweep > 180.0, SweepDirection = SweepDirection.Clockwise });

        var pg = new PathGeometry();
        pg.Figures!.Add(fig);
        return pg;
    }
}
