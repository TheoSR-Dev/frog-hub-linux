using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace FrogHub.UI;

public partial class CaptureOverlayWindow : Window
{
    private Point _startDip;
    private bool _dragging;

    public PixelRect? CapturedPixelRect { get; private set; }

    public CaptureOverlayWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (Screens.All.Count > 0)
        {
            var minX = Screens.All.Min(s => s.Bounds.X);
            var minY = Screens.All.Min(s => s.Bounds.Y);
            var maxX = Screens.All.Max(s => s.Bounds.Right);
            var maxY = Screens.All.Max(s => s.Bounds.Bottom);
            var scale = RenderScaling > 0 ? RenderScaling : 1.0;

            Position = new PixelPoint(minX, minY);
            Width = (maxX - minX) / scale;
            Height = (maxY - minY) / scale;
        }
        else
        {
            WindowState = WindowState.FullScreen;
        }

        Activate();
        Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CapturedPixelRect = null;
            Close(false);
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _startDip = e.GetPosition(OverlayCanvas);
        _dragging = true;
        SelectionRect.IsVisible = true;
        UpdateSelection(_startDip, _startDip);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging)
        {
            UpdateSelection(_startDip, e.GetPosition(OverlayCanvas));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        e.Pointer.Capture(null);

        var endDip = e.GetPosition(OverlayCanvas);
        var rectDip = CreateRect(_startDip, endDip);
        if (rectDip.Width < 8 || rectDip.Height < 8)
        {
            CapturedPixelRect = null;
            Close(false);
            return;
        }

        var topLeftScreen = this.PointToScreen(new Point(rectDip.X, rectDip.Y));
        var bottomRightScreen = this.PointToScreen(new Point(rectDip.Right, rectDip.Bottom));
        var pxX = topLeftScreen.X;
        var pxY = topLeftScreen.Y;
        var pxW = Math.Max(0, bottomRightScreen.X - topLeftScreen.X);
        var pxH = Math.Max(0, bottomRightScreen.Y - topLeftScreen.Y);

        CapturedPixelRect = new PixelRect(pxX, pxY, pxW, pxH);
        Close(true);
    }

    private void UpdateSelection(Point a, Point b)
    {
        var r = CreateRect(a, b);
        Canvas.SetLeft(SelectionRect, r.X);
        Canvas.SetTop(SelectionRect, r.Y);
        SelectionRect.Width = r.Width;
        SelectionRect.Height = r.Height;
    }

    private static Rect CreateRect(Point a, Point b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
}
