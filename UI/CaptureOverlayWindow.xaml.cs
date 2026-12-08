using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPoint = System.Windows.Point;

namespace FrogHub.UI;

public partial class CaptureOverlayWindow : Window
{
    private WpfPoint _startDip;
    private bool _dragging;

    public Int32Rect? CapturedPixelRect { get; private set; }

    public CaptureOverlayWindow()
    {
        InitializeComponent();
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
        Loaded += (_, _) =>
        {
            Activate();
            Focus();
        };
    }

    protected override void OnKeyDown(WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CapturedPixelRect = null;
            DialogResult = false;
            Close();
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnMouseLeftButtonDown(WpfMouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _startDip = e.GetPosition(OverlayCanvas);
        _dragging = true;
        SelectionRect.Visibility = Visibility.Visible;
        UpdateSelection(_startDip, _startDip);
        CaptureMouse();
    }

    protected override void OnMouseMove(WpfMouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            UpdateSelection(_startDip, e.GetPosition(OverlayCanvas));
        }
    }

    protected override void OnMouseLeftButtonUp(WpfMouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        ReleaseMouseCapture();

        var endDip = e.GetPosition(OverlayCanvas);
        var rectDip = CreateRect(_startDip, endDip);
        if (rectDip.Width < 8 || rectDip.Height < 8)
        {
            CapturedPixelRect = null;
            DialogResult = false;
            Close();
            return;
        }

        var topLeftScreen = PointToScreen(new WpfPoint(rectDip.X, rectDip.Y));
        var bottomRightScreen = PointToScreen(new WpfPoint(rectDip.Right, rectDip.Bottom));
        var pxX = (int)Math.Round(topLeftScreen.X);
        var pxY = (int)Math.Round(topLeftScreen.Y);
        var pxW = (int)Math.Round(bottomRightScreen.X - topLeftScreen.X);
        var pxH = (int)Math.Round(bottomRightScreen.Y - topLeftScreen.Y);

        CapturedPixelRect = new Int32Rect(pxX, pxY, pxW, pxH);
        DialogResult = true;
        Close();
    }

    private void UpdateSelection(WpfPoint a, WpfPoint b)
    {
        var r = CreateRect(a, b);
        Canvas.SetLeft(SelectionRect, r.X);
        Canvas.SetTop(SelectionRect, r.Y);
        SelectionRect.Width = r.Width;
        SelectionRect.Height = r.Height;
    }

    private static Rect CreateRect(WpfPoint a, WpfPoint b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
}
