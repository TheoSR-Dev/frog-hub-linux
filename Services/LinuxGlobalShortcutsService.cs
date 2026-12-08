using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using FrogHub.Models;
using Tmds.DBus.Protocol;

namespace FrogHub.Services;

/// <summary>
/// Native Linux global shortcuts service with automatic backend selection:
/// 1. KDE Plasma (Wayland &amp; X11): org.kde.kglobalaccel over session D-Bus (press + release events).
/// 2. XDG Desktop Portal (GNOME / Hyprland / other Wayland): org.freedesktop.portal.GlobalShortcuts.
/// 3. Pure X11 fallback: libX11.so.6 XGrabKey loop.
/// </summary>
public sealed class LinuxGlobalShortcutsService : IDisposable
{
    private const string KdeComponentUnique = "frog-hub";
    private const string KdeComponentFriendly = "F.R.O.G. Hub";

    internal const string ActionHudPrimary = "hud_primary";
    internal const string ActionHudSecondary = "hud_secondary";
    internal const string ActionPushToTalk = "push_to_talk";
    internal const string ActionCapture = "capture";
    internal const string ActionRadial = "radial_wheel";

    private readonly object _sync = new();
    private readonly List<ShortcutSpec> _currentSpecs = [];

    private Connection? _dbus;
    private IDisposable? _pressedSub;
    private IDisposable? _releasedSub;
    private string _activeBackend = "none";
    private string? _portalSessionPath;

    // X11 fallback state
    private CancellationTokenSource? _x11Cts;
    private Thread? _x11Thread;

    private bool _started;
    private bool _disposed;

    public string ActiveBackend => _activeBackend;

    public event Action? TextHudTriggered;
    public event Action? CaptureTriggered;
    public event Action? RadialHotkeyTriggered;
    public event Action? PushToTalkStarted;
    public event Action? PushToTalkStopped;

    internal sealed record ShortcutSpec(string Id, string Description, HotkeyBinding Binding);

    public void UpdateConfig(FrogConfig config)
    {
        var specs = BuildShortcutSpecs(config);
        bool shouldApply;
        lock (_sync)
        {
            _currentSpecs.Clear();
            _currentSpecs.AddRange(specs);
            shouldApply = _started && !_disposed;
        }

        if (shouldApply)
        {
            _ = Task.Run(ApplyShortcutsAsync);
        }
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_started || _disposed)
            {
                return;
            }

            _started = true;
        }

        _ = Task.Run(InitializeAsync);
    }

    internal static List<ShortcutSpec> BuildShortcutSpecs(FrogConfig config)
    {
        var list = new List<ShortcutSpec>();

        if (HotkeyBinding.TryParse(config.TextHudHotkey, out var primary))
        {
            list.Add(new ShortcutSpec(ActionHudPrimary, "Ouvrir HUD F.R.O.G.", primary));
        }

        if (HotkeyBinding.TryParse(config.SecondaryTextHudHotkey, out var secondary))
        {
            list.Add(new ShortcutSpec(ActionHudSecondary, "Ouvrir HUD F.R.O.G. (secondaire)", secondary));
        }

        if (HotkeyBinding.TryParse(config.PushToTalkHotkey, out var ptt))
        {
            list.Add(new ShortcutSpec(ActionPushToTalk, "Push-to-Talk vocal F.R.O.G.", ptt));
        }

        if (HotkeyBinding.TryParse(config.CaptureHotkey, out var capture))
        {
            list.Add(new ShortcutSpec(ActionCapture, "Capture Vision F.R.O.G.", capture));
        }

        if (config.RadialEnabled && HotkeyBinding.TryParse(config.RadialHotkey, out var radial))
        {
            list.Add(new ShortcutSpec(ActionRadial, "Roue Radiale F.R.O.G.", radial));
        }

        return list;
    }

    private async Task InitializeAsync()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        try
        {
            var sessionAddress = Address.Session;
            if (!string.IsNullOrWhiteSpace(sessionAddress))
            {
                var conn = new Connection(sessionAddress);
                await conn.ConnectAsync().ConfigureAwait(false);
                _dbus = conn;

                if (await TryStartKdeGlobalAccelAsync(conn).ConfigureAwait(false))
                {
                    _activeBackend = "kde-kglobalaccel";
                    Logger.Info("Linux global shortcuts active via KDE KGlobalAccel (D-Bus).");
                    return;
                }

                if (await TryStartPortalGlobalShortcutsAsync(conn).ConfigureAwait(false))
                {
                    _activeBackend = "xdg-portal";
                    Logger.Info("Linux global shortcuts active via XDG Desktop Portal GlobalShortcuts.");
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("D-Bus global shortcuts initialization failed", ex);
        }

        if (!PlatformProcess.IsWaylandSession && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            StartX11Fallback();
            _activeBackend = "x11-xgrabkey";
            Logger.Info("Linux global shortcuts active via X11 XGrabKey.");
            return;
        }

        Logger.Info("No Linux global shortcuts daemon detected; use desktop shortcuts with FROG CLI IPC.");
    }

    private async Task ApplyShortcutsAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (_activeBackend == "kde-kglobalaccel" && _dbus is not null)
            {
                await RegisterKdeShortcutsAsync(_dbus, forceSet: true).ConfigureAwait(false);
            }
            else if (_activeBackend == "xdg-portal" && _dbus is not null && !string.IsNullOrWhiteSpace(_portalSessionPath))
            {
                await BindPortalShortcutsAsync(_dbus, _portalSessionPath).ConfigureAwait(false);
            }
            else if (_activeBackend == "x11-xgrabkey")
            {
                StopX11Fallback();
                StartX11Fallback();
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to re-apply Linux global shortcuts", ex);
        }
    }

    // =========================================================================
    // Backend 1: KDE Plasma org.kde.kglobalaccel (Wayland & X11)
    // =========================================================================

    private async Task<bool> TryStartKdeGlobalAccelAsync(Connection conn)
    {
        try
        {
            if (!await NameHasOwnerAsync(conn, "org.kde.kglobalaccel").ConfigureAwait(false))
            {
                return false;
            }

            await RegisterKdeShortcutsAsync(conn, forceSet: true).ConfigureAwait(false);

            var componentPath = await GetKdeComponentPathAsync(conn, KdeComponentUnique).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(componentPath))
            {
                Logger.Error("KGlobalAccel getComponent returned empty path.");
                return false;
            }

            _pressedSub = await conn.AddMatchAsync<(string Component, string Action)>(
                new MatchRule
                {
                    Type = MessageType.Signal,
                    Sender = "org.kde.kglobalaccel",
                    Path = componentPath,
                    Interface = "org.kde.kglobalaccel.Component",
                    Member = "globalShortcutPressed"
                },
                static (Message msg, object? _) =>
                {
                    var r = msg.GetBodyReader();
                    return (r.ReadString(), r.ReadString());
                },
                (ex, payload, _, _) =>
                {
                    if (ex is null && string.Equals(payload.Component, KdeComponentUnique, StringComparison.Ordinal))
                    {
                        DispatchShortcutActivated(payload.Action);
                    }
                },
                ObserverFlags.None,
                null,
                null,
                false).ConfigureAwait(false);

            _releasedSub = await conn.AddMatchAsync<(string Component, string Action)>(
                new MatchRule
                {
                    Type = MessageType.Signal,
                    Sender = "org.kde.kglobalaccel",
                    Path = componentPath,
                    Interface = "org.kde.kglobalaccel.Component",
                    Member = "globalShortcutReleased"
                },
                static (Message msg, object? _) =>
                {
                    var r = msg.GetBodyReader();
                    return (r.ReadString(), r.ReadString());
                },
                (ex, payload, _, _) =>
                {
                    if (ex is null && string.Equals(payload.Component, KdeComponentUnique, StringComparison.Ordinal))
                    {
                        DispatchShortcutDeactivated(payload.Action);
                    }
                },
                ObserverFlags.None,
                null,
                null,
                false).ConfigureAwait(false);

            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("KDE KGlobalAccel setup failed", ex);
            return false;
        }
    }

    private async Task RegisterKdeShortcutsAsync(Connection conn, bool forceSet)
    {
        List<ShortcutSpec> specs;
        lock (_sync)
        {
            specs = [.. _currentSpecs];
        }

        // KGlobalAccel::SetShortcutFlag: SetPresent = 2, NoAutoloading = 4
        const uint setPresent = 2;
        const uint noAutoloading = 4;
        var flags = forceSet ? (setPresent | noAutoloading) : setPresent;

        foreach (var spec in specs)
        {
            var qtKey = spec.Binding.ToQtKeyCode();
            if (qtKey == 0)
            {
                continue;
            }

            var actionId = new[] { KdeComponentUnique, spec.Id, KdeComponentFriendly, spec.Description };

            var regMsg = BuildKdeDoRegisterMessage(conn, actionId);
            await conn.CallMethodAsync(regMsg).ConfigureAwait(false);

            var setMsg = BuildKdeSetShortcutMessage(conn, actionId, qtKey, flags);
            var result = await conn.CallMethodAsync(
                setMsg,
                static (Message msg, object? _) => msg.GetBodyReader().ReadArrayOfInt32()).ConfigureAwait(false);

            Logger.Info($"KGlobalAccel bound '{spec.Id}' (requested=0x{qtKey:X}, active=[{string.Join(",", result.Select(k => $"0x{k:X}"))}]).");
        }
    }

    private static MessageBuffer BuildKdeDoRegisterMessage(Connection conn, string[] actionId)
    {
        using var writer = conn.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: "org.kde.kglobalaccel",
            path: "/kglobalaccel",
            @interface: "org.kde.KGlobalAccel",
            signature: "as",
            member: "doRegister");
        writer.WriteArray(actionId);
        return writer.CreateMessage();
    }

    private static MessageBuffer BuildKdeSetShortcutMessage(Connection conn, string[] actionId, int qtKey, uint flags)
    {
        using var writer = conn.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: "org.kde.kglobalaccel",
            path: "/kglobalaccel",
            @interface: "org.kde.KGlobalAccel",
            signature: "asaiu",
            member: "setShortcut");
        writer.WriteArray(actionId);
        writer.WriteArray(new[] { qtKey });
        writer.WriteUInt32(flags);
        return writer.CreateMessage();
    }

    private static Task<string> GetKdeComponentPathAsync(Connection conn, string componentUnique)
    {
        var msg = BuildGetKdeComponentMessage(conn, componentUnique);
        return conn.CallMethodAsync(
            msg,
            static (Message m, object? _) => m.GetBodyReader().ReadObjectPathAsString());
    }

    private static MessageBuffer BuildGetKdeComponentMessage(Connection conn, string componentUnique)
    {
        using var writer = conn.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: "org.kde.kglobalaccel",
            path: "/kglobalaccel",
            @interface: "org.kde.KGlobalAccel",
            signature: "s",
            member: "getComponent");
        writer.WriteString(componentUnique);
        return writer.CreateMessage();
    }

    private void DeactivateKdeShortcutsSync()
    {
        if (_dbus is null)
        {
            return;
        }

        List<ShortcutSpec> specs;
        lock (_sync)
        {
            specs = [.. _currentSpecs];
        }

        foreach (var spec in specs)
        {
            try
            {
                var actionId = new[] { KdeComponentUnique, spec.Id, KdeComponentFriendly, spec.Description };
                using var writer = _dbus.GetMessageWriter();
                writer.WriteMethodCallHeader(
                    destination: "org.kde.kglobalaccel",
                    path: "/kglobalaccel",
                    @interface: "org.kde.KGlobalAccel",
                    signature: "as",
                    member: "setInactive");
                writer.WriteArray(actionId);
                _dbus.TrySendMessage(writer.CreateMessage());
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    // =========================================================================
    // Backend 2: XDG Desktop Portal org.freedesktop.portal.GlobalShortcuts
    // =========================================================================

    private async Task<bool> TryStartPortalGlobalShortcutsAsync(Connection conn)
    {
        try
        {
            if (!await NameHasOwnerAsync(conn, "org.freedesktop.portal.Desktop").ConfigureAwait(false))
            {
                return false;
            }

            var sessionToken = $"frog_session_{Guid.NewGuid():N}";
            var handleToken = $"frog_req_{Guid.NewGuid():N}";
            var uniqueSender = (conn.UniqueName ?? string.Empty).TrimStart(':').Replace('.', '_');
            var expectedReqPath = $"/org/freedesktop/portal/desktop/request/{uniqueSender}/{handleToken}";

            var sessionReadyTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var respSub = await conn.AddMatchAsync<(uint Code, string? SessionHandle)>(
                new MatchRule
                {
                    Type = MessageType.Signal,
                    Sender = "org.freedesktop.portal.Desktop",
                    Path = expectedReqPath,
                    Interface = "org.freedesktop.portal.Request",
                    Member = "Response"
                },
                static (Message msg, object? _) =>
                {
                    var r = msg.GetBodyReader();
                    var code = r.ReadUInt32();
                    var dict = r.ReadDictionaryOfStringToVariantValue();
                    string? handle = null;
                    if (dict.TryGetValue("session_handle", out var val))
                    {
                        handle = val.GetString();
                    }
                    return (code, handle);
                },
                (ex, payload, _, _) =>
                {
                    if (ex is not null || payload.Code != 0)
                    {
                        sessionReadyTcs.TrySetResult(null);
                    }
                    else
                    {
                        sessionReadyTcs.TrySetResult(payload.SessionHandle);
                    }
                },
                ObserverFlags.None,
                null,
                null,
                false).ConfigureAwait(false);

            var createMsg = BuildPortalCreateSessionMessage(conn, handleToken, sessionToken);
            await conn.CallMethodAsync(createMsg).ConfigureAwait(false);

            var completed = await Task.WhenAny(sessionReadyTcs.Task, Task.Delay(5000)).ConfigureAwait(false);
            if (completed != sessionReadyTcs.Task)
            {
                return false;
            }

            var sessionPath = await sessionReadyTcs.Task.ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(sessionPath))
            {
                return false;
            }

            _portalSessionPath = sessionPath;

            _pressedSub = await conn.AddMatchAsync<(string Session, string ShortcutId)>(
                new MatchRule
                {
                    Type = MessageType.Signal,
                    Sender = "org.freedesktop.portal.Desktop",
                    Path = "/org/freedesktop/portal/desktop",
                    Interface = "org.freedesktop.portal.GlobalShortcuts",
                    Member = "Activated"
                },
                static (Message msg, object? _) =>
                {
                    var r = msg.GetBodyReader();
                    return (r.ReadObjectPathAsString(), r.ReadString());
                },
                (ex, payload, _, _) =>
                {
                    if (ex is null && string.Equals(payload.Session, _portalSessionPath, StringComparison.Ordinal))
                    {
                        DispatchShortcutActivated(payload.ShortcutId);
                    }
                },
                ObserverFlags.None,
                null,
                null,
                false).ConfigureAwait(false);

            _releasedSub = await conn.AddMatchAsync<(string Session, string ShortcutId)>(
                new MatchRule
                {
                    Type = MessageType.Signal,
                    Sender = "org.freedesktop.portal.Desktop",
                    Path = "/org/freedesktop/portal/desktop",
                    Interface = "org.freedesktop.portal.GlobalShortcuts",
                    Member = "Deactivated"
                },
                static (Message msg, object? _) =>
                {
                    var r = msg.GetBodyReader();
                    return (r.ReadObjectPathAsString(), r.ReadString());
                },
                (ex, payload, _, _) =>
                {
                    if (ex is null && string.Equals(payload.Session, _portalSessionPath, StringComparison.Ordinal))
                    {
                        DispatchShortcutDeactivated(payload.ShortcutId);
                    }
                },
                ObserverFlags.None,
                null,
                null,
                false).ConfigureAwait(false);

            await BindPortalShortcutsAsync(conn, sessionPath).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("XDG Portal GlobalShortcuts setup failed", ex);
            return false;
        }
    }

    private static MessageBuffer BuildPortalCreateSessionMessage(Connection conn, string handleToken, string sessionToken)
    {
        using var writer = conn.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: "org.freedesktop.portal.Desktop",
            path: "/org/freedesktop/portal/desktop",
            @interface: "org.freedesktop.portal.GlobalShortcuts",
            signature: "a{sv}",
            member: "CreateSession");
        var dict = writer.WriteDictionaryStart();
        writer.WriteDictionaryEntryStart();
        writer.WriteString("handle_token");
        writer.WriteVariantString(handleToken);
        writer.WriteDictionaryEntryStart();
        writer.WriteString("session_handle_token");
        writer.WriteVariantString(sessionToken);
        writer.WriteDictionaryEnd(dict);
        return writer.CreateMessage();
    }

    private Task BindPortalShortcutsAsync(Connection conn, string sessionPath)
    {
        List<ShortcutSpec> specs;
        lock (_sync)
        {
            specs = [.. _currentSpecs];
        }

        var msg = BuildPortalBindShortcutsMessage(conn, sessionPath, specs);
        return conn.CallMethodAsync(msg);
    }

    private static MessageBuffer BuildPortalBindShortcutsMessage(Connection conn, string sessionPath, List<ShortcutSpec> specs)
    {
        using var writer = conn.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: "org.freedesktop.portal.Desktop",
            path: "/org/freedesktop/portal/desktop",
            @interface: "org.freedesktop.portal.GlobalShortcuts",
            signature: "oa(sa{sv})sa{sv}",
            member: "BindShortcuts");

        writer.WriteObjectPath(sessionPath);

        var arr = writer.WriteArrayStart(DBusType.Struct);
        foreach (var spec in specs)
        {
            writer.WriteStructureStart();
            writer.WriteString(spec.Id);
            var props = writer.WriteDictionaryStart();
            writer.WriteDictionaryEntryStart();
            writer.WriteString("description");
            writer.WriteVariantString(spec.Description);
            var trigger = spec.Binding.ToXdgTrigger();
            if (!string.IsNullOrWhiteSpace(trigger))
            {
                writer.WriteDictionaryEntryStart();
                writer.WriteString("preferred_trigger");
                writer.WriteVariantString(trigger);
            }
            writer.WriteDictionaryEnd(props);
        }
        writer.WriteArrayEnd(arr);

        writer.WriteString(string.Empty); // parent_window

        var opts = writer.WriteDictionaryStart();
        writer.WriteDictionaryEntryStart();
        writer.WriteString("handle_token");
        writer.WriteVariantString($"frog_bind_{Guid.NewGuid():N}");
        writer.WriteDictionaryEnd(opts);

        return writer.CreateMessage();
    }

    private static Task<bool> NameHasOwnerAsync(Connection conn, string busName)
    {
        var msg = BuildNameHasOwnerMessage(conn, busName);
        return conn.CallMethodAsync(
            msg,
            static (Message m, object? _) => m.GetBodyReader().ReadBool());
    }

    private static MessageBuffer BuildNameHasOwnerMessage(Connection conn, string busName)
    {
        using var writer = conn.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: "org.freedesktop.DBus",
            path: "/org/freedesktop/DBus",
            @interface: "org.freedesktop.DBus",
            signature: "s",
            member: "NameHasOwner");
        writer.WriteString(busName);
        return writer.CreateMessage();
    }

    // =========================================================================
    // Backend 3: Native X11 XGrabKey fallback (non-KDE X11 sessions)
    // =========================================================================

    private void StartX11Fallback()
    {
        StopX11Fallback();
        _x11Cts = new CancellationTokenSource();
        var ct = _x11Cts.Token;

        _x11Thread = new Thread(() => RunX11Loop(ct))
        {
            IsBackground = true,
            Name = "FrogHub-X11Hotkeys"
        };
        _x11Thread.Start();
    }

    private void StopX11Fallback()
    {
        _x11Cts?.Cancel();
        _x11Cts?.Dispose();
        _x11Cts = null;
        _x11Thread = null;
    }

    private void RunX11Loop(CancellationToken ct)
    {
        var display = X11Native.XOpenDisplay(IntPtr.Zero);
        if (display == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var root = X11Native.XDefaultRootWindow(display);
            List<ShortcutSpec> specs;
            lock (_sync)
            {
                specs = [.. _currentSpecs];
            }

            var grabbed = new List<(string Id, int Keycode, uint ModMask)>();
            uint[] lockVariants = [0, X11Native.LockMask, X11Native.Mod2Mask, X11Native.LockMask | X11Native.Mod2Mask];

            foreach (var spec in specs)
            {
                var keysym = spec.Binding.ToX11KeySym();
                if (keysym == 0) continue;
                var keycode = X11Native.XKeysymToKeycode(display, keysym);
                if (keycode == 0) continue;

                uint modMask = 0;
                if (spec.Binding.Shift) modMask |= X11Native.ShiftMask;
                if (spec.Binding.Ctrl) modMask |= X11Native.ControlMask;
                if (spec.Binding.Alt) modMask |= X11Native.Mod1Mask;
                if (spec.Binding.Super) modMask |= X11Native.Mod4Mask;

                foreach (var extra in lockVariants)
                {
                    X11Native.XGrabKey(display, keycode, modMask | extra, root, true, X11Native.GrabModeAsync, X11Native.GrabModeAsync);
                }

                grabbed.Add((spec.Id, keycode, modMask));
            }

            X11Native.XSelectInput(display, root, X11Native.KeyPressMask | X11Native.KeyReleaseMask);
            X11Native.XFlush(display);

            var ev = new byte[192];
            while (!ct.IsCancellationRequested)
            {
                if (X11Native.XPending(display) <= 0)
                {
                    Thread.Sleep(25);
                    continue;
                }

                X11Native.XNextEvent(display, ev);
                var evType = BitConverter.ToInt32(ev, 0);
                if (evType is not (X11Native.KeyPress or X11Native.KeyRelease))
                {
                    continue;
                }

                var state = BitConverter.ToUInt32(ev, 80) & ~(X11Native.LockMask | X11Native.Mod2Mask);
                var keycode = (int)BitConverter.ToUInt32(ev, 84);

                foreach (var g in grabbed)
                {
                    if (g.Keycode == keycode && g.ModMask == state)
                    {
                        if (evType == X11Native.KeyPress)
                        {
                            DispatchShortcutActivated(g.Id);
                        }
                        else if (evType == X11Native.KeyRelease)
                        {
                            DispatchShortcutDeactivated(g.Id);
                        }
                        break;
                    }
                }
            }

            foreach (var g in grabbed)
            {
                foreach (var extra in lockVariants)
                {
                    X11Native.XUngrabKey(display, g.Keycode, g.ModMask | extra, root);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("X11 hotkey loop error", ex);
        }
        finally
        {
            X11Native.XCloseDisplay(display);
        }
    }

    private void DispatchShortcutActivated(string actionId)
    {
        Dispatcher.UIThread.Post(() =>
        {
            switch (actionId)
            {
                case ActionHudPrimary:
                case ActionHudSecondary:
                    TextHudTriggered?.Invoke();
                    break;
                case ActionCapture:
                    CaptureTriggered?.Invoke();
                    break;
                case ActionRadial:
                    RadialHotkeyTriggered?.Invoke();
                    break;
                case ActionPushToTalk:
                    PushToTalkStarted?.Invoke();
                    break;
            }
        });
    }

    private void DispatchShortcutDeactivated(string actionId)
    {
        if (actionId == ActionPushToTalk)
        {
            Dispatcher.UIThread.Post(() => PushToTalkStopped?.Invoke());
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        if (_activeBackend == "kde-kglobalaccel")
        {
            DeactivateKdeShortcutsSync();
        }

        StopX11Fallback();
        _pressedSub?.Dispose();
        _pressedSub = null;
        _releasedSub?.Dispose();
        _releasedSub = null;
        _dbus?.Dispose();
        _dbus = null;
    }

    private static class X11Native
    {
        public const int KeyPress = 2;
        public const int KeyRelease = 3;
        public const int GrabModeAsync = 1;
        public const long KeyPressMask = 1L << 0;
        public const long KeyReleaseMask = 1L << 1;

        public const uint ShiftMask = 1 << 0;
        public const uint LockMask = 1 << 1;
        public const uint ControlMask = 1 << 2;
        public const uint Mod1Mask = 1 << 3;
        public const uint Mod2Mask = 1 << 4;
        public const uint Mod4Mask = 1 << 6;

        [DllImport("libX11.so.6")]
        public static extern IntPtr XOpenDisplay(IntPtr displayName);

        [DllImport("libX11.so.6")]
        public static extern int XCloseDisplay(IntPtr display);

        [DllImport("libX11.so.6")]
        public static extern IntPtr XDefaultRootWindow(IntPtr display);

        [DllImport("libX11.so.6")]
        public static extern int XKeysymToKeycode(IntPtr display, ulong keysym);

        [DllImport("libX11.so.6")]
        public static extern int XGrabKey(IntPtr display, int keycode, uint modifiers, IntPtr grabWindow, bool ownerEvents, int pointerMode, int keyboardMode);

        [DllImport("libX11.so.6")]
        public static extern int XUngrabKey(IntPtr display, int keycode, uint modifiers, IntPtr grabWindow);

        [DllImport("libX11.so.6")]
        public static extern int XSelectInput(IntPtr display, IntPtr window, long eventMask);

        [DllImport("libX11.so.6")]
        public static extern int XFlush(IntPtr display);

        [DllImport("libX11.so.6")]
        public static extern int XPending(IntPtr display);

        [DllImport("libX11.so.6")]
        public static extern int XNextEvent(IntPtr display, [Out] byte[] eventReturn);
    }
}
