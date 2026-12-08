using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Threading;
using FrogHub.Models;

namespace FrogHub.Services;

public readonly record struct HotkeyBinding(bool Ctrl, bool Shift, bool Alt, int VirtualKey, bool Super = false)
{
    public static bool TryParse(string? spec, out HotkeyBinding binding)
    {
        binding = default;
        if (string.IsNullOrWhiteSpace(spec))
        {
            return false;
        }

        var ctrl = false;
        var shift = false;
        var alt = false;
        var super = false;
        var vk = 0;

        foreach (var rawPart in spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var part = rawPart.ToUpperInvariant();
            switch (part)
            {
                case "CTRL":
                case "CONTROL":
                    ctrl = true;
                    break;
                case "SHIFT":
                    shift = true;
                    break;
                case "ALT":
                    alt = true;
                    break;
                case "SUPER":
                case "META":
                case "WIN":
                    super = true;
                    break;
                case "SPACE":
                case "ESPACE":
                    vk = 0x20;
                    break;
                case "ENTER":
                case "RETURN":
                    vk = 0x0D;
                    break;
                case "TAB":
                    vk = 0x09;
                    break;
                default:
                    if (part.Length == 1 && char.IsLetterOrDigit(part[0]))
                    {
                        vk = part[0];
                    }
                    else if (part.StartsWith('F') && int.TryParse(part[1..], out var fn) && fn is >= 1 and <= 24)
                    {
                        vk = 0x70 + (fn - 1);
                    }
                    else
                    {
                        return false;
                    }
                    break;
            }
        }

        if (vk == 0)
        {
            return false;
        }

        binding = new HotkeyBinding(ctrl, shift, alt, vk, super);
        return true;
    }

    public bool Matches(bool ctrlDown, bool shiftDown, bool altDown, int vkCode) =>
        vkCode == VirtualKey && Ctrl == ctrlDown && Shift == shiftDown && Alt == altDown;

    /// <summary>
    /// Converts this hotkey to a Qt 6 combined keycode used by KDE KGlobalAccel (e.g. Qt::ALT | Qt::Key_J).
    /// </summary>
    public int ToQtKeyCode()
    {
        var key = VirtualKey switch
        {
            0x20 => 0x20,          // Qt::Key_Space
            0x09 => 0x01000001,    // Qt::Key_Tab
            0x0D => 0x01000004,    // Qt::Key_Return
            >= 0x30 and <= 0x39 => VirtualKey,
            >= 0x41 and <= 0x5A => VirtualKey,
            >= 0x70 and <= 0x87 => 0x01000030 + (VirtualKey - 0x70), // Qt::Key_F1..F24
            _ => 0
        };

        if (key == 0)
        {
            return 0;
        }

        var mods = 0;
        if (Shift) mods |= 0x02000000; // Qt::ShiftModifier
        if (Ctrl) mods |= 0x04000000;  // Qt::ControlModifier
        if (Alt) mods |= 0x08000000;   // Qt::AltModifier
        if (Super) mods |= 0x10000000; // Qt::MetaModifier
        return mods | key;
    }

    /// <summary>
    /// Converts this hotkey to an XDG Shortcuts Specification trigger (e.g. "CTRL+SHIFT+space", "ALT+j").
    /// </summary>
    public string ToXdgTrigger()
    {
        var keyName = VirtualKey switch
        {
            0x20 => "space",
            0x09 => "Tab",
            0x0D => "Return",
            >= 0x30 and <= 0x39 => ((char)VirtualKey).ToString(),
            >= 0x41 and <= 0x5A => char.ToLowerInvariant((char)VirtualKey).ToString(),
            >= 0x70 and <= 0x87 => $"F{VirtualKey - 0x70 + 1}",
            _ => string.Empty
        };

        if (string.IsNullOrEmpty(keyName))
        {
            return string.Empty;
        }

        var parts = new System.Collections.Generic.List<string>(5);
        if (Ctrl) parts.Add("CTRL");
        if (Alt) parts.Add("ALT");
        if (Shift) parts.Add("SHIFT");
        if (Super) parts.Add("LOGO");
        parts.Add(keyName);
        return string.Join("+", parts);
    }

    /// <summary>
    /// Converts this hotkey to an X11 KeySym value for XKeysymToKeycode / XGrabKey.
    /// </summary>
    public ulong ToX11KeySym() => VirtualKey switch
    {
        0x20 => 0x0020,                                // XK_space
        0x09 => 0xFF09,                                // XK_Tab
        0x0D => 0xFF0D,                                // XK_Return
        >= 0x30 and <= 0x39 => (ulong)VirtualKey,      // XK_0..XK_9
        >= 0x41 and <= 0x5A => (ulong)char.ToLowerInvariant((char)VirtualKey), // XK_a..XK_z
        >= 0x70 and <= 0x87 => (ulong)(0xFFBE + (VirtualKey - 0x70)),          // XK_F1..XK_F24
        _ => 0
    };
}

/// <summary>
/// Unified input service:
/// - Windows: low-level mouse + keyboard hooks for radial wheel, global hotkeys, and top-edge drag.
/// - Linux: managed via Tray, window pointer events, and CLI IPC (for Wayland/KDE global shortcuts).
/// </summary>
public sealed class UnifiedInputService : IDisposable
{
    private static readonly IntPtr ReplayedTag = new(0x46524F47); // "FROG"
    private const double DragOpenThresholdPx = 14.0;

    private readonly DispatcherTimer? _holdTimer;
    private readonly NativeMethods.LowLevelHookProc? _mouseProc;
    private readonly NativeMethods.LowLevelHookProc? _keyboardProc;
    private readonly LinuxGlobalShortcutsService? _linuxShortcuts;

    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;
    private bool _disposed;

    // Radial wheel state
    private bool _holdPending;
    private int _holdPressX;
    private int _holdPressY;
    private bool _openedOnThisPress;
    private bool _swallowNextMiddleUp;
    private volatile bool _isRadialOpen;
    private int _radialSessionId;
    private int _moveDispatchPending;
    private int _latestMoveX;
    private int _latestMoveY;

    // HUD hotkeys & top-edge drag state
    private HotkeyBinding _textHotkey;
    private HotkeyBinding _secondaryTextHotkey;
    private HotkeyBinding _pttHotkey;
    private HotkeyBinding _captureHotkey;
    private bool _pttActive;
    private bool _textHotkeyDown;
    private bool _captureHotkeyDown;
    private bool _topEdgeEnabled = true;
    private bool _leftMouseDown;
    private NativeMethods.POINT _topDragStart;
    private bool _topDragDistanceMet;
    private DateTime _lastTopEdgeTriggerUtc = DateTime.MinValue;

    public bool RadialEnabled { get; set; } = true;
    public bool RestrictToShellSurfaces { get; set; } = true;
    public bool CanCycleWheels { get; set; }
    public TriggerMode RadialMode { get; set; } = TriggerMode.Click;
    public int RadialHoldDelayMs { get; set; } = 220;
    public Func<int, int, bool>? IsPointInsideRadialMenu { get; set; }

    public bool IsRadialOpen => _isRadialOpen;
    public int CurrentRadialSessionId => Volatile.Read(ref _radialSessionId);

    // Radial events
    public event Action<int, int, int>? RadialOpenRequested;
    public event Action<int, int>? RadialPointerMoved;
    public event Action<int>? RadialCycleWheelRequested;
    public event Action? RadialMiddleReleased;
    public event Action<int, int>? RadialLeftClicked;
    public event Action? RadialDismissRequested;

    // HUD events
    public event Action? TextHudTriggered;
    public event Action? CaptureTriggered;
    public event Action? RadialHotkeyTriggered;
    public event Action? PushToTalkStarted;
    public event Action? PushToTalkStopped;
    public event Action<int, int>? TopEdgeDragTriggered;

    public UnifiedInputService()
    {
        if (OperatingSystem.IsWindows())
        {
            _mouseProc = MouseHookCallback;
            _keyboardProc = KeyboardHookCallback;
            _holdTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(220), DispatcherPriority.Normal, OnHoldTimerTick);
            _holdTimer.Stop();
        }
        else if (OperatingSystem.IsLinux())
        {
            _linuxShortcuts = new LinuxGlobalShortcutsService();
            _linuxShortcuts.TextHudTriggered += () => TextHudTriggered?.Invoke();
            _linuxShortcuts.CaptureTriggered += () => CaptureTriggered?.Invoke();
            _linuxShortcuts.RadialHotkeyTriggered += () => RadialHotkeyTriggered?.Invoke();
            _linuxShortcuts.PushToTalkStarted += () => PushToTalkStarted?.Invoke();
            _linuxShortcuts.PushToTalkStopped += () => PushToTalkStopped?.Invoke();
        }
    }

    public void UpdateConfig(FrogConfig config)
    {
        RadialEnabled = config.RadialEnabled;
        RadialMode = config.RadialTriggerMode;
        RadialHoldDelayMs = Math.Clamp(config.RadialHoldDelayMs, 80, 1500);
        RestrictToShellSurfaces = config.RadialRestrictToShellSurfaces;
        CanCycleWheels = config.Wheels.Count > 1;

        HotkeyBinding.TryParse(config.TextHudHotkey, out _textHotkey);
        HotkeyBinding.TryParse(config.SecondaryTextHudHotkey, out _secondaryTextHotkey);
        HotkeyBinding.TryParse(config.PushToTalkHotkey, out _pttHotkey);
        HotkeyBinding.TryParse(config.CaptureHotkey, out _captureHotkey);
        _topEdgeEnabled = config.AutoShowOnTopEdgeDrag;

        _linuxShortcuts?.UpdateConfig(config);
    }

    public void Start()
    {
        if (OperatingSystem.IsLinux())
        {
            _linuxShortcuts?.Start();
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        if (_mouseHook == IntPtr.Zero && _mouseProc is not null)
        {
            _mouseHook = InstallHook(NativeMethods.WH_MOUSE_LL, _mouseProc);
        }

        if (_keyboardHook == IntPtr.Zero && _keyboardProc is not null)
        {
            _keyboardHook = InstallHook(NativeMethods.WH_KEYBOARD_LL, _keyboardProc);
        }

        Logger.Info($"Unified Windows hooks installed (mouse={_mouseHook != IntPtr.Zero}, kbd={_keyboardHook != IntPtr.Zero})");
    }

    public int ForceOpenRadialFromUi()
    {
        var sid = Interlocked.Increment(ref _radialSessionId);
        _isRadialOpen = true;
        return sid;
    }

    public void SetRadialOpen(bool open) => _isRadialOpen = open;

    private static IntPtr InstallHook(int hookType, NativeMethods.LowLevelHookProc proc)
    {
        var handle = NativeMethods.SetWindowsHookEx(hookType, proc, IntPtr.Zero, 0);
        if (handle == IntPtr.Zero)
        {
            using var curProcess = Process.GetCurrentProcess();
            using var curModule = curProcess.MainModule;
            var hMod = NativeMethods.GetModuleHandle(curModule?.ModuleName);
            handle = NativeMethods.SetWindowsHookEx(hookType, proc, hMod, 0);
        }

        return handle;
    }

    private void OnHoldTimerTick(object? sender, EventArgs e)
    {
        _holdTimer?.Stop();
        if (!_holdPending)
        {
            return;
        }

        _holdPending = false;
        if (!IsMiddleButtonPhysicallyDown())
        {
            _swallowNextMiddleUp = false;
            return;
        }

        var sid = Interlocked.Increment(ref _radialSessionId);
        _openedOnThisPress = true;
        _isRadialOpen = true;
        RadialOpenRequested?.Invoke(_holdPressX, _holdPressY, sid);
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
            var isInjectedReplay = (info.flags & NativeMethods.LLMHF_INJECTED) != 0 && info.dwExtraInfo == ReplayedTag;
            var msg = wParam.ToInt32();

            if (!isInjectedReplay && (info.flags & NativeMethods.LLMHF_INJECTED) == 0)
            {
                switch (msg)
                {
                    case NativeMethods.WM_MBUTTONDOWN:
                        if (_isRadialOpen)
                        {
                            if (CanCycleWheels)
                            {
                                _holdPending = false;
                                _openedOnThisPress = false;
                                _swallowNextMiddleUp = true;
                                Dispatcher.UIThread.Post(() => RadialCycleWheelRequested?.Invoke(1));
                                return new IntPtr(1);
                            }

                            _isRadialOpen = false;
                            Interlocked.Increment(ref _radialSessionId);
                            _holdPending = false;
                            _openedOnThisPress = false;
                            _swallowNextMiddleUp = true;
                            Dispatcher.UIThread.Post(() => RadialDismissRequested?.Invoke());
                            return new IntPtr(1);
                        }

                        _holdPending = false;
                        if (!RadialEnabled || (RestrictToShellSurfaces && !ShellSurfaceDetector.IsAllowedSurface(info.pt.x, info.pt.y)))
                        {
                            break;
                        }

                        if (RadialMode == TriggerMode.Click)
                        {
                            var sid = Interlocked.Increment(ref _radialSessionId);
                            _isRadialOpen = true;
                            _openedOnThisPress = true;
                            _swallowNextMiddleUp = true;
                            var px = info.pt.x;
                            var py = info.pt.y;
                            Dispatcher.UIThread.Post(() => RadialOpenRequested?.Invoke(px, py, sid));
                            return new IntPtr(1);
                        }

                        _holdPending = true;
                        _holdPressX = info.pt.x;
                        _holdPressY = info.pt.y;
                        _openedOnThisPress = false;
                        _swallowNextMiddleUp = true;
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (_holdPending && _holdTimer is not null)
                            {
                                _holdTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(80, RadialHoldDelayMs));
                                _holdTimer.Start();
                            }
                        });
                        return new IntPtr(1);

                    case NativeMethods.WM_MBUTTONUP:
                        if (_holdPending)
                        {
                            _holdPending = false;
                            _swallowNextMiddleUp = false;
                            Dispatcher.UIThread.Post(() =>
                            {
                                _holdTimer?.Stop();
                                ReplayMiddleClick();
                            });
                            return new IntPtr(1);
                        }

                        if (_openedOnThisPress || _swallowNextMiddleUp)
                        {
                            var wasOpened = _openedOnThisPress;
                            _openedOnThisPress = false;
                            _swallowNextMiddleUp = false;
                            if (wasOpened)
                            {
                                Dispatcher.UIThread.Post(() => RadialMiddleReleased?.Invoke());
                            }
                            return new IntPtr(1);
                        }
                        break;

                    case NativeMethods.WM_MOUSEWHEEL:
                        if (_isRadialOpen && CanCycleWheels)
                        {
                            var delta = unchecked((short)((info.mouseData >> 16) & 0xFFFF));
                            if (delta != 0)
                            {
                                var step = delta > 0 ? -1 : 1;
                                Dispatcher.UIThread.Post(() => RadialCycleWheelRequested?.Invoke(step));
                                return new IntPtr(1);
                            }
                        }
                        break;

                    case NativeMethods.WM_MOUSEMOVE:
                        if (_holdPending)
                        {
                            if (!IsMiddleButtonPhysicallyDown())
                            {
                                _holdPending = false;
                                _swallowNextMiddleUp = false;
                                Dispatcher.UIThread.Post(() => _holdTimer?.Stop());
                                break;
                            }

                            var dx = info.pt.x - _holdPressX;
                            var dy = info.pt.y - _holdPressY;
                            if ((dx * dx + dy * dy) >= (DragOpenThresholdPx * DragOpenThresholdPx))
                            {
                                _holdPending = false;
                                _openedOnThisPress = true;
                                _isRadialOpen = true;
                                var sid = Interlocked.Increment(ref _radialSessionId);
                                var ox = _holdPressX;
                                var oy = _holdPressY;
                                var mx = info.pt.x;
                                var my = info.pt.y;
                                Dispatcher.UIThread.Post(() =>
                                {
                                    _holdTimer?.Stop();
                                    RadialOpenRequested?.Invoke(ox, oy, sid);
                                    RadialPointerMoved?.Invoke(mx, my);
                                });
                            }
                        }
                        else if (_isRadialOpen)
                        {
                            QueueRadialPointerMove(info.pt.x, info.pt.y);
                        }
                        else if (_topEdgeEnabled && _leftMouseDown)
                        {
                            if (!_topDragDistanceMet)
                            {
                                var dx = info.pt.x - _topDragStart.x;
                                var dy = info.pt.y - _topDragStart.y;
                                if ((dx * dx) + (dy * dy) >= 24 * 24)
                                {
                                    _topDragDistanceMet = true;
                                }
                            }

                            if (_topDragDistanceMet &&
                                (DateTime.UtcNow - _lastTopEdgeTriggerUtc).TotalMilliseconds > 1200 &&
                                IsAtMonitorTopCenter(info.pt, _topDragStart))
                            {
                                _lastTopEdgeTriggerUtc = DateTime.UtcNow;
                                var x = info.pt.x;
                                var y = info.pt.y;
                                Dispatcher.UIThread.Post(() => TopEdgeDragTriggered?.Invoke(x, y));
                            }
                        }
                        break;

                    case NativeMethods.WM_LBUTTONDOWN:
                        if (_isRadialOpen)
                        {
                            _isRadialOpen = false;
                            Interlocked.Increment(ref _radialSessionId);
                            var lx = info.pt.x;
                            var ly = info.pt.y;
                            var inside = IsPointInsideRadialMenu?.Invoke(lx, ly) ?? false;
                            if (inside)
                            {
                                Dispatcher.UIThread.Post(() => RadialLeftClicked?.Invoke(lx, ly));
                                return new IntPtr(1);
                            }

                            Dispatcher.UIThread.Post(() => RadialDismissRequested?.Invoke());
                        }
                        else if (_topEdgeEnabled)
                        {
                            _leftMouseDown = true;
                            _topDragStart = info.pt;
                            _topDragDistanceMet = false;
                        }
                        break;

                    case NativeMethods.WM_LBUTTONUP:
                        _leftMouseDown = false;
                        _topDragDistanceMet = false;
                        break;

                    case NativeMethods.WM_RBUTTONDOWN:
                        if (_isRadialOpen)
                        {
                            _isRadialOpen = false;
                            Interlocked.Increment(ref _radialSessionId);
                            var inside = IsPointInsideRadialMenu?.Invoke(info.pt.x, info.pt.y) ?? false;
                            Dispatcher.UIThread.Post(() => RadialDismissRequested?.Invoke());
                            if (inside)
                            {
                                return new IntPtr(1);
                            }
                        }
                        break;
                }
            }
        }

        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();
            var info = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
            var vk = (int)info.vkCode;
            var isKeyDown = msg is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN;
            var isKeyUp = msg is NativeMethods.WM_KEYUP or NativeMethods.WM_SYSKEYUP;

            if (isKeyDown && _isRadialOpen && vk == NativeMethods.VK_ESCAPE)
            {
                _isRadialOpen = false;
                Interlocked.Increment(ref _radialSessionId);
                Dispatcher.UIThread.Post(() => RadialDismissRequested?.Invoke());
                return new IntPtr(1);
            }

            var ctrlDown = IsModifierDown(NativeMethods.VK_CONTROL);
            var shiftDown = IsModifierDown(NativeMethods.VK_SHIFT);
            var altDown = IsModifierDown(NativeMethods.VK_MENU);
            var isAltGr = IsModifierDown(NativeMethods.VK_RMENU) && !IsModifierDown(NativeMethods.VK_LMENU);

            if (isKeyDown)
            {
                if (!isAltGr && _pttHotkey.VirtualKey != 0 && _pttHotkey.Matches(ctrlDown, shiftDown, altDown, vk))
                {
                    if (!_pttActive)
                    {
                        _pttActive = true;
                        Dispatcher.UIThread.Post(() => PushToTalkStarted?.Invoke());
                    }

                    return new IntPtr(1);
                }

                var matchesPrimaryText = _textHotkey.VirtualKey != 0 &&
                    (!(_textHotkey.Alt && isAltGr)) &&
                    _textHotkey.Matches(ctrlDown, shiftDown, altDown, vk);
                var matchesSecondaryText = _secondaryTextHotkey.VirtualKey != 0 &&
                    (!(_secondaryTextHotkey.Alt && isAltGr)) &&
                    _secondaryTextHotkey.Matches(ctrlDown, shiftDown, altDown, vk);

                if (matchesPrimaryText || matchesSecondaryText)
                {
                    if (!_textHotkeyDown)
                    {
                        _textHotkeyDown = true;
                        Dispatcher.UIThread.Post(() => TextHudTriggered?.Invoke());
                    }

                    return new IntPtr(1);
                }

                if (_captureHotkey.VirtualKey != 0 &&
                    (!(_captureHotkey.Alt && isAltGr)) &&
                    _captureHotkey.Matches(ctrlDown, shiftDown, altDown, vk))
                {
                    if (!_captureHotkeyDown)
                    {
                        _captureHotkeyDown = true;
                        Dispatcher.UIThread.Post(() => CaptureTriggered?.Invoke());
                    }

                    return new IntPtr(1);
                }
            }
            else if (isKeyUp)
            {
                if (vk == _textHotkey.VirtualKey || vk == _secondaryTextHotkey.VirtualKey)
                {
                    _textHotkeyDown = false;
                }

                if (vk == _captureHotkey.VirtualKey)
                {
                    _captureHotkeyDown = false;
                }

                if (_pttActive &&
                    (vk == _pttHotkey.VirtualKey ||
                     (_pttHotkey.Ctrl && IsCtrlKey(vk)) ||
                     (_pttHotkey.Alt && IsAltKey(vk)) ||
                     (_pttHotkey.Shift && IsShiftKey(vk))))
                {
                    _pttActive = false;
                    Dispatcher.UIThread.Post(() => PushToTalkStopped?.Invoke());
                    if (vk == _pttHotkey.VirtualKey)
                    {
                        return new IntPtr(1);
                    }
                }
            }
        }

        return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private void QueueRadialPointerMove(int x, int y)
    {
        Volatile.Write(ref _latestMoveX, x);
        Volatile.Write(ref _latestMoveY, y);
        if (Interlocked.Exchange(ref _moveDispatchPending, 1) == 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref _moveDispatchPending, 0);
                if (_isRadialOpen)
                {
                    RadialPointerMoved?.Invoke(Volatile.Read(ref _latestMoveX), Volatile.Read(ref _latestMoveY));
                }
            });
        }
    }

    private static void ReplayMiddleClick()
    {
        var inputs = new NativeMethods.INPUT[2];
        inputs[0] = new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_MOUSE,
            mi = new NativeMethods.MOUSEINPUT { dwFlags = NativeMethods.MOUSEEVENTF_MIDDLEDOWN, dwExtraInfo = ReplayedTag }
        };
        inputs[1] = new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_MOUSE,
            mi = new NativeMethods.MOUSEINPUT { dwFlags = NativeMethods.MOUSEEVENTF_MIDDLEUP, dwExtraInfo = ReplayedTag }
        };
        _ = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static bool IsAtMonitorTopCenter(NativeMethods.POINT pt, NativeMethods.POINT dragStart)
    {
        var hMon = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(hMon, ref mi))
        {
            return false;
        }

        if (dragStart.y <= mi.rcMonitor.top + 36)
        {
            return false;
        }

        var width = mi.rcMonitor.right - mi.rcMonitor.left;
        var centerLeft = mi.rcMonitor.left + (width * 0.25);
        var centerRight = mi.rcMonitor.left + (width * 0.75);
        return pt.y <= mi.rcMonitor.top + 8 && pt.x >= centerLeft && pt.x <= centerRight;
    }

    private static bool IsMiddleButtonPhysicallyDown() => (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MBUTTON) & 0x8000) != 0;
    private static bool IsModifierDown(int vk) => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;
    private static bool IsCtrlKey(int vk) => vk is 0x11 or 0xA2 or 0xA3;
    private static bool IsShiftKey(int vk) => vk is 0x10 or 0xA0 or 0xA1;
    private static bool IsAltKey(int vk) => vk is 0x12 or 0xA4 or 0xA5;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _holdTimer?.Stop();
        _linuxShortcuts?.Dispose();

        if (OperatingSystem.IsWindows())
        {
            if (_mouseHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }

            if (_keyboardHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_keyboardHook);
                _keyboardHook = IntPtr.Zero;
            }
        }
    }
}
