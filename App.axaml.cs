using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FrogHub.Models;
using FrogHub.Services;
using FrogHub.UI;

namespace FrogHub;

public partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private ConfigService _configService = null!;
    private FrogConfig _config = null!;
    private UnifiedInputService? _inputService;
    private SystemTelemetryService? _telemetryService;
    private UniversalSearchService? _searchService;
    private ClipboardHistoryService? _clipboardService;
    private TimerService? _timerService;
    private WorkspaceService? _workspaceService;
    private ActionExecutor? _actionExecutor;
    private LmStudioClient? _lmClient;
    private AudioCaptureService? _audioCapture;
    private WhisperSttService? _whisperStt;
    private TtsService? _tts;

    private RadialWindow? _radialWindow;
    private FrogHudWindow? _hud;
    private TrayManager? _tray;

    private int _currentWheelIndex;
    private int _activeRadialSessionId;
    private bool _isCaptureOverlayOpen;
    private bool _lastQueryWasVoice;
    private CancellationTokenSource? _queryCts;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.Exit += (_, _) => DisposeAllServices();

            InitializeFrogHub(desktop.Args ?? Program.StartupArgs);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void InitializeFrogHub(string[] args)
    {
        var launchedAtStartup = args.Any(a => string.Equals(a, "--startup", StringComparison.OrdinalIgnoreCase));

        _configService = new ConfigService();
        _config = _configService.LoadOrCreate();

        if (_config.StartWithWindows)
        {
            StartupManager.CleanupLegacyStartupEntries();
            StartupManager.SetEnabled(true);
        }

        _timerService = new TimerService();
        _timerService.TimerElapsed += OnTimerElapsed;

        _workspaceService = new WorkspaceService(_timerService);
        _actionExecutor = new ActionExecutor(_timerService, _workspaceService, CopyToClipboard);
        _lmClient = new LmStudioClient();
        _audioCapture = new AudioCaptureService();
        _whisperStt = new WhisperSttService();
        _tts = new TtsService();
        _searchService = new UniversalSearchService();
        _clipboardService = new ClipboardHistoryService(maxUnpinned: _config.MaxClipboardHistory);
        _telemetryService = new SystemTelemetryService(useUiTimer: true);

        _radialWindow = new RadialWindow();
        WireRadialDirectEvents();
        ApplyActiveWheel();

        _hud = new FrogHudWindow();
        _hud.InitializeServices(_config, _searchService, _clipboardService, _timerService);
        WireHudEvents();

        _telemetryService.TelemetryUpdated += snap =>
        {
            _ = UpdateHudTelemetryAsync(snap);
        };

        _clipboardService.StartListening(_hud);
        _clipboardService.NewTextCopied += entry =>
        {
            if (_config.AutoShowOnClipboard)
            {
                Dispatcher.UIThread.Post(() => _hud.ShowAmbientClipboardToast(entry, _config.AmbientToastSeconds));
            }
        };
        _clipboardService.HistoryChanged += () => Dispatcher.UIThread.Post(() => _hud?.RefreshClipboardVault());

        _inputService = new UnifiedInputService
        {
            IsPointInsideRadialMenu = (x, y) => _radialWindow.IsPointInsideMenuBounds(x, y)
        };
        _inputService.UpdateConfig(_config);
        WireInputEvents();
        _inputService.Start();

        _tray = new TrayManager(_config);
        WireTrayEvents();

        if (Program.IpcService is { } ipc)
        {
            ipc.CommandReceived += OnIpcCommandReceived;
            ipc.StartListening();
        }

        _hud.AddActivity("SYS", "F.R.O.G. initialisé (Roue + Command Center prêts).");
        Logger.Info($"F.R.O.G. started cleanly on {Environment.OSVersion}.");

        if (!launchedAtStartup)
        {
            var status = OperatingSystem.IsWindows()
                ? "F.R.O.G. en ligne · Tab = Command Center · Clic molette = Roue"
                : $"F.R.O.G. Linux · {_config.SecondaryTextHudHotkey} = HUD · {_config.RadialHotkey} = Roue · Tab = CMD";
            OpenHudExpanded(openCommandCenter: false, statusMessage: status);
        }
    }

    private void OnIpcCommandReceived(string command)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (command.StartsWith("workspace:", StringComparison.OrdinalIgnoreCase))
            {
                var target = command["workspace:".Length..].Trim();
                var ws = WorkspaceService.FindWorkspace(_config, target);
                if (ws is not null)
                {
                    OnActivateWorkspaceRequested(ws);
                }
                return;
            }

            switch (command.ToLowerInvariant())
            {
                case "toggle-hud":
                    if (_hud?.IsVisible == true) _hud.HideHud();
                    else OpenHudExpanded(openCommandCenter: false, statusMessage: "F.R.O.G. prêt");
                    break;
                case "show-hud":
                    OpenHudExpanded(openCommandCenter: false, statusMessage: "F.R.O.G. prêt");
                    break;
                case "command-center":
                    OpenHudExpanded(openCommandCenter: true);
                    break;
                case "radial":
                    if (_radialWindow?.IsVisible == true) CloseRadialMenu();
                    else OpenRadialFromTray();
                    break;
                case "capture":
                    OnCaptureTriggered();
                    break;
                case "ptt-toggle":
                    if (_audioCapture?.IsRecording == true) OnPushToTalkStopped();
                    else OnPushToTalkStarted();
                    break;
                case "ptt-start":
                    OnPushToTalkStarted();
                    break;
                case "ptt-stop":
                    OnPushToTalkStopped();
                    break;
                case "settings":
                    OpenSettingsDialog();
                    break;
            }
        });
    }

    private void WireRadialDirectEvents()
    {
        if (_radialWindow is null) return;

        _radialWindow.DirectItemClicked += item =>
        {
            CloseRadialMenu();
            _ = AppLauncher.LaunchOrFocus(item);
            _hud?.AddActivity("ROUE", $"Lancé : {item.Name}");
        };
        _radialWindow.DirectCenterHubClicked += () =>
        {
            CloseRadialMenu();
            OpenHudExpanded(openCommandCenter: false);
        };
        _radialWindow.DirectWheelCycleRequested += CycleWheel;
        _radialWindow.DirectDismissRequested += CloseRadialMenu;
    }

    private void WireHudEvents()
    {
        if (_hud is null) return;

        _hud.VisibilityStateChanged += visible =>
        {
            if (visible) _telemetryService?.Start();
            else _telemetryService?.Stop();
        };

        _hud.QuerySubmitted += async (prompt, attachments) =>
        {
            _lastQueryWasVoice = false;
            await ProcessQueryAsync(prompt, attachments);
        };

        _hud.PendingActionsConfirmed += OnPendingActionsConfirmed;
        _hud.AntigravityRequested += OnOpenAntigravityRequested;
        _hud.StartLmStudioRequested += OnStartLmStudioRequested;
        _hud.CaptureRequested += OnCaptureTriggered;
        _hud.PushToTalkMousePressed += OnPushToTalkStarted;
        _hud.PushToTalkMouseReleased += OnPushToTalkStopped;
        _hud.WorkspaceActivatedRequested += OnActivateWorkspaceRequested;
        _hud.QuickObsidianNoteRequested += OnQuickObsidianNoteRequested;
        _hud.OpenSettingsRequested += OpenSettingsDialog;
    }

    private void WireInputEvents()
    {
        if (_inputService is null) return;

        _inputService.RadialOpenRequested += OnRadialOpenRequested;
        _inputService.RadialPointerMoved += (x, y) => _radialWindow?.UpdatePointer(x, y);
        _inputService.RadialCycleWheelRequested += CycleWheel;
        _inputService.RadialMiddleReleased += OnRadialMiddleReleased;
        _inputService.RadialLeftClicked += OnRadialLeftClicked;
        _inputService.RadialDismissRequested += CloseRadialMenu;

        _inputService.TextHudTriggered += () =>
        {
            if (_hud?.IsVisible == true) _hud.HideHud();
            else OpenHudExpanded(openCommandCenter: false);
        };
        _inputService.RadialHotkeyTriggered += () =>
        {
            if (_radialWindow?.IsVisible == true) CloseRadialMenu();
            else OpenRadialFromTray();
        };
        _inputService.CaptureTriggered += OnCaptureTriggered;
        _inputService.PushToTalkStarted += OnPushToTalkStarted;
        _inputService.PushToTalkStopped += OnPushToTalkStopped;
        _inputService.TopEdgeDragTriggered += (_, _) => OpenHudExpanded(openCommandCenter: false, statusMessage: "Zone bord haut activée");
    }

    private void WireTrayEvents()
    {
        if (_tray is null) return;

        _tray.OpenHudRequested += () => OpenHudExpanded(openCommandCenter: false);
        _tray.OpenCommandCenterRequested += () => OpenHudExpanded(openCommandCenter: true);
        _tray.OpenRadialRequested += OpenRadialFromTray;
        _tray.CaptureRequested += OnCaptureTriggered;
        _tray.ActivateWorkspaceRequested += OnActivateWorkspaceRequested;
        _tray.StartLmStudioRequested += OnStartLmStudioRequested;
        _tray.OpenSettingsRequested += OpenSettingsDialog;
        _tray.ToggleStartupRequested += enabled =>
        {
            _config.StartWithWindows = enabled;
            if (enabled) StartupManager.CleanupLegacyStartupEntries();
            StartupManager.SetEnabled(enabled);
            _configService.Save(_config);
        };
        _tray.OpenConfigRequested += () => OpenFileWithShell(_configService.ConfigPath);
        _tray.OpenLogRequested += () => OpenFileWithShell(Logger.LogFilePath);
        _tray.ExitRequested += ShutdownApp;
    }

    // --- Radial Menu Handlers ---

    private void OnRadialOpenRequested(int physX, int physY, int sessionId)
    {
        if (_radialWindow is null || _config.Wheels.Count == 0) return;
        _activeRadialSessionId = sessionId;
        ApplyActiveWheel();
        _radialWindow.ShowAt(physX, physY);
    }

    private void OpenRadialFromTray()
    {
        if (_inputService is null || _radialWindow is null || _config.Wheels.Count == 0) return;
        var sid = _inputService.ForceOpenRadialFromUi();
        _activeRadialSessionId = sid;
        ApplyActiveWheel();

        if (OperatingSystem.IsWindows() && NativeMethods.GetCursorPos(out var pt))
        {
            _radialWindow.ShowAt(pt.x, pt.y);
            return;
        }

        _radialWindow.ShowCenteredOnPrimaryScreen();
    }

    private void CycleWheel(int step)
    {
        if (_config.Wheels.Count <= 1 || _radialWindow is null) return;
        _currentWheelIndex = ((_currentWheelIndex + step) % _config.Wheels.Count + _config.Wheels.Count) % _config.Wheels.Count;
        var wheel = _config.Wheels[_currentWheelIndex];
        int cx = 0, cy = 0;
        if (OperatingSystem.IsWindows() && NativeMethods.GetCursorPos(out var cur))
        {
            cx = cur.x;
            cy = cur.y;
        }
        _radialWindow.SwitchWheel(wheel.Name, _currentWheelIndex, _config.Wheels.Count, wheel.Items, cx, cy);
    }

    private void OnRadialMiddleReleased()
    {
        if (_config.RadialTriggerMode != TriggerMode.Hold || _radialWindow is null) return;
        if (OperatingSystem.IsWindows() && NativeMethods.GetCursorPos(out var cur) && _radialWindow.IsPointInsideCenterHub(cur.x, cur.y))
        {
            CloseRadialMenu();
            OpenHudExpanded(openCommandCenter: false);
            return;
        }

        ExecuteHoveredRadialItemAndClose();
    }

    private void OnRadialLeftClicked(int physX, int physY)
    {
        if (_radialWindow is null) return;
        if (_radialWindow.IsPointInsideCenterHub(physX, physY))
        {
            CloseRadialMenu();
            OpenHudExpanded(openCommandCenter: false);
            return;
        }

        if (_radialWindow.IsPointOnRing(physX, physY))
        {
            _radialWindow.UpdatePointer(physX, physY);
            ExecuteHoveredRadialItemAndClose();
            return;
        }

        CloseRadialMenu();
    }

    private void ExecuteHoveredRadialItemAndClose()
    {
        var item = _radialWindow?.HoveredItem;
        CloseRadialMenu();
        if (item is not null)
        {
            _ = AppLauncher.LaunchOrFocus(item);
            _hud?.AddActivity("ROUE", $"Lancé : {item.Name}");
        }
    }

    private void CloseRadialMenu()
    {
        _inputService?.SetRadialOpen(false);
        _radialWindow?.HideMenu();
        _ = _activeRadialSessionId;
    }

    private void ApplyActiveWheel()
    {
        if (_radialWindow is null || _config.Wheels.Count == 0) return;
        _currentWheelIndex = Math.Clamp(_currentWheelIndex, 0, _config.Wheels.Count - 1);
        var wheel = _config.Wheels[_currentWheelIndex];
        _radialWindow.SetWheel(wheel.Name, _currentWheelIndex, _config.Wheels.Count, wheel.Items);
    }

    // --- HUD, AI & Hub Handlers ---

    private void OpenHudExpanded(bool openCommandCenter, string? statusMessage = null)
    {
        _hud?.ShowExpanded(activateFocus: true, openCommandCenter: openCommandCenter, statusMessage: statusMessage);
    }

    private async Task UpdateHudTelemetryAsync(SystemTelemetrySnapshot snap)
    {
        if (_hud is null || !_hud.IsVisible || _lmClient is null) return;
        var (online, model) = await _lmClient.CheckAvailabilityAsync(_config);
        Dispatcher.UIThread.Post(() => _hud?.UpdateTelemetry(snap, online, model));
    }

    private async Task ProcessQueryAsync(string prompt, IReadOnlyList<AttachmentItem> attachments)
    {
        if (_hud is null || _lmClient is null || _actionExecutor is null) return;

        _queryCts?.Cancel();
        _queryCts?.Dispose();
        _queryCts = new CancellationTokenSource();
        var ct = _queryCts.Token;

        try
        {
            _hud.SetVisualState(HudVisualState.Thinking, "Analyse F.R.O.G. en cours...");
            var response = OfflineIntentMatcher.TryMatch(_config, prompt, attachments);

            if (response is null)
            {
                response = await _lmClient.AskAsync(_config, prompt, attachments, ct);
            }

            if (ct.IsCancellationRequested) return;

            var autoNotes = new List<string>();
            foreach (var action in response.Actions.Where(a => !a.RequiresConfirmation))
            {
                var res = await _actionExecutor.ExecuteAsync(_config, action);
                autoNotes.Add(res.Message);
                _hud.AddActivity(action.Type.ToUpperInvariant(), res.Message, !res.Success);
            }

            _hud.ClearAttachments();
            _hud.DisplayResponse(response);
            foreach (var note in autoNotes)
            {
                _hud.AppendReplyNote(note);
            }

            if (ShouldSpeakResponse() && !string.IsNullOrWhiteSpace(response.Reply))
            {
                _tts?.SpeakAsync(_config, response.Reply);
            }
        }
        catch (OperationCanceledException)
        {
            // Replaced by newer query.
        }
        catch (Exception ex)
        {
            Logger.Error("ProcessQueryAsync failed", ex);
            _hud.SetVisualState(HudVisualState.Error, "Erreur interne.");
        }
    }

    private bool ShouldSpeakResponse() =>
        (_lastQueryWasVoice && _config.SpeakOnVoiceTrigger) ||
        (!_lastQueryWasVoice && _config.SpeakOnTextTrigger);

    private async void OnPendingActionsConfirmed(IReadOnlyList<ProposedAction> actions)
    {
        if (_hud is null || _actionExecutor is null) return;
        try
        {
            _hud.SetVisualState(HudVisualState.Thinking, "Exécution approuvée...");
            var results = new List<string>();
            var allOk = true;
            foreach (var action in actions)
            {
                var res = await _actionExecutor.ExecuteAsync(_config, action);
                allOk &= res.Success;
                results.Add(res.Message);
                _hud.AddActivity(action.Type.ToUpperInvariant(), res.Message, !res.Success);
            }

            _hud.AppendReplyNote(string.Join("\n", results));
            _hud.SetVisualState(allOk ? HudVisualState.Idle : HudVisualState.Error,
                allOk ? "Actions exécutées." : "Certaines actions ont échoué.");
        }
        catch (Exception ex)
        {
            Logger.Error("OnPendingActionsConfirmed failed", ex);
            _hud.SetVisualState(HudVisualState.Error, "Erreur lors de l'exécution.");
        }
    }

    private async void OnActivateWorkspaceRequested(WorkspaceMode ws)
    {
        if (_workspaceService is null || _hud is null) return;
        try
        {
            _hud.SetVisualState(HudVisualState.Thinking, $"Lancement mode {ws.Name}...");
            var res = await _workspaceService.ActivateAsync(_config, ws);
            _hud.AddActivity("MODE", res.Message, !res.Success);
            _hud.ShowExpanded(activateFocus: true, statusMessage: res.Message);
            _hud.SetVisualState(res.Success ? HudVisualState.Idle : HudVisualState.Error, res.Message);
        }
        catch (Exception ex)
        {
            Logger.Error("OnActivateWorkspaceRequested failed", ex);
        }
    }

    private async void OnQuickObsidianNoteRequested(string content)
    {
        if (_actionExecutor is null || _hud is null) return;
        var res = await _actionExecutor.ExecuteAsync(_config, new ProposedAction
        {
            Type = "obsidian_quick_note",
            Args = new Dictionary<string, string> { ["content"] = content }
        });
        _searchService?.InvalidateCache();
        _hud.RefreshObsidianNotes();
        _hud.AddActivity("OBSIDIAN", res.Message, !res.Success);
        _tray?.ShowBalloon("F.R.O.G. · Obsidian", res.Message);
    }

    private void OnOpenAntigravityRequested(string prompt)
    {
        if (_actionExecutor is null || _hud is null) return;
        var res = _actionExecutor.EscalateToAntigravity(_config, prompt);
        _hud.AddActivity("ANTIGRAVITY", res.Message, !res.Success);
        _hud.SetVisualState(res.Success ? HudVisualState.Idle : HudVisualState.Error, res.Message);
    }

    private async void OnStartLmStudioRequested()
    {
        if (_hud is null) return;
        try
        {
            _hud.SetVisualState(HudVisualState.Thinking, "Démarrage LM Studio (:1234)...");
            var (started, msg) = await AppLauncher.StartLmStudioServerAsync(_config);
            _hud.AddActivity("LM STUDIO", msg, !started);
            _hud.ShowExpanded(activateFocus: true, statusMessage: msg);
            _hud.SetVisualState(started ? HudVisualState.Idle : HudVisualState.Error, msg);
        }
        catch (Exception ex)
        {
            Logger.Error("OnStartLmStudioRequested failed", ex);
        }
    }

    private async void OnCaptureTriggered()
    {
        if (_hud is null || _isCaptureOverlayOpen) return;
        _isCaptureOverlayOpen = true;
        var wasVisible = _hud.IsVisible;
        if (wasVisible) _hud.HideHud();

        try
        {
            AttachmentItem? captured = null;

            if (ScreenCaptureService.UsesNativeInteractiveRegionPicker)
            {
                await Task.Delay(120);
                captured = await ScreenCaptureService.CaptureInteractiveLinuxAsync();
            }
            else
            {
                var overlay = new CaptureOverlayWindow();
                var tcs = new TaskCompletionSource<bool>();
                overlay.Closed += (_, _) => tcs.TrySetResult(overlay.CapturedPixelRect.HasValue);
                overlay.Show();
                var ok = await tcs.Task;
                if (ok && overlay.CapturedPixelRect is { } rect)
                {
                    captured = ScreenCaptureService.CaptureRegion(rect);
                }
            }

            if (captured is not null)
            {
                _hud.AddAttachment(captured);
                _hud.AddActivity("VISION", captured.DisplayName);
                _hud.ShowExpanded(activateFocus: true, statusMessage: "Capture jointe — pose ta question");
                return;
            }

            if (wasVisible) _hud.ShowExpanded(activateFocus: true);
        }
        catch (Exception ex)
        {
            Logger.Error("OnCaptureTriggered failed", ex);
            if (wasVisible) _hud.ShowExpanded(activateFocus: true);
        }
        finally
        {
            _isCaptureOverlayOpen = false;
        }
    }

    private void OnPushToTalkStarted()
    {
        if (_hud is null || _audioCapture is null) return;
        _tts?.Stop();
        if (_audioCapture.StartRecording())
        {
            _hud.ShowExpanded(activateFocus: false, statusMessage: "À l'écoute… relâche pour envoyer");
            _hud.SetVisualState(HudVisualState.Listening, "À l'écoute… relâche pour envoyer");
        }
        else
        {
            _hud.ShowExpanded(activateFocus: true, statusMessage: "Aucun microphone détecté.");
            _hud.SetVisualState(HudVisualState.Error, "Aucun microphone détecté.");
        }
    }

    private async void OnPushToTalkStopped()
    {
        if (_hud is null || _audioCapture is null || _whisperStt is null) return;
        try
        {
            var wav = _audioCapture.StopRecording();
            if (wav is null)
            {
                _hud.SetVisualState(HudVisualState.Idle, "Enregistrement trop court.");
                return;
            }

            if (!WhisperSttService.IsModelAvailable(_config))
            {
                _hud.SetVisualState(HudVisualState.Thinking, "Téléchargement Whisper local...");
                var progress = new Progress<string>(msg => Dispatcher.UIThread.Post(() => _hud.SetVisualState(HudVisualState.Thinking, msg)));
                var ready = await _whisperStt.EnsureModelDownloadedAsync(_config, progress);
                if (!ready)
                {
                    _hud.SetVisualState(HudVisualState.Error, "Échec téléchargement Whisper.");
                    return;
                }
            }

            _hud.SetVisualState(HudVisualState.Thinking, "Transcription locale...");
            var transcript = await _whisperStt.TranscribeWavAsync(_config, wav);
            if (string.IsNullOrWhiteSpace(transcript))
            {
                _hud.SetVisualState(HudVisualState.Idle, "Rien entendu — réessaie.");
                return;
            }

            _lastQueryWasVoice = true;
            await ProcessQueryAsync(transcript, _hud.Attachments.ToList());
        }
        catch (Exception ex)
        {
            Logger.Error("Push-to-Talk failed", ex);
            _hud.SetVisualState(HudVisualState.Error, "Erreur transcription.");
        }
    }

    private async void OpenSettingsDialog()
    {
        _hud?.SetSuppressDeactivateHide(true);
        try
        {
            var dlg = new SettingsWindow(_config);
            var tcs = new TaskCompletionSource<bool>();
            dlg.Closed += (_, _) => tcs.TrySetResult(dlg.SavedConfig is not null);
            dlg.Show();

            var saved = await tcs.Task;
            if (saved && dlg.SavedConfig is { } updated)
            {
                _config = updated;
                _configService.Save(_config);
                if (_config.StartWithWindows) StartupManager.CleanupLegacyStartupEntries();
                StartupManager.SetEnabled(_config.StartWithWindows);
                _inputService?.UpdateConfig(_config);
                _tray?.RebuildWorkspaces(_config.Workspaces);
                _tray?.SetStartupChecked(_config.StartWithWindows);
                IconExtractor.ClearCache();
                ApplyActiveWheel();
                _searchService?.InvalidateCache();
                _hud?.InitializeServices(_config, _searchService!, _clipboardService!, _timerService!);
                _hud?.AddActivity("CONFIG", "Réglages F.R.O.G. mis à jour.");
            }
        }
        catch (Exception ex)
        {
            Logger.Error("OpenSettingsDialog failed", ex);
        }
        finally
        {
            _hud?.SetSuppressDeactivateHide(false);
            if (_hud?.IsVisible == true)
            {
                _hud.ShowExpanded(activateFocus: true);
            }
        }
    }

    private void OnTimerElapsed(TimerEntry entry)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _tray?.ShowBalloon("F.R.O.G. · Minuteur terminé", entry.Label);
            _hud?.AddActivity("TIMER", $"Terminé : {entry.Label}");
            _tts?.SpeakAsync(_config, $"Temps écoulé : {entry.Label}.");
        });
    }

    private void CopyToClipboard(string text)
    {
        _clipboardService?.SetSystemClipboardText(text);
    }

    private static void OpenFileWithShell(string path)
    {
        if (File.Exists(path))
        {
            PlatformProcess.OpenWithShell(path);
        }
        else
        {
            Logger.Error($"File not found: '{path}'");
        }
    }

    private void ShutdownApp()
    {
        DisposeAllServices();
        _desktop?.Shutdown();
    }

    private void DisposeAllServices()
    {
        _queryCts?.Cancel();
        _queryCts?.Dispose();
        _queryCts = null;

        _inputService?.Dispose();
        _inputService = null;
        _telemetryService?.Dispose();
        _telemetryService = null;
        _clipboardService?.Dispose();
        _clipboardService = null;
        _timerService?.Dispose();
        _timerService = null;
        _audioCapture?.Dispose();
        _audioCapture = null;
        _whisperStt?.Dispose();
        _whisperStt = null;
        _tts?.Dispose();
        _tts = null;
        _lmClient?.Dispose();
        _lmClient = null;
        _tray?.Dispose();
        _tray = null;

        _radialWindow?.PrepareForExit();
        _radialWindow?.Close();
        _hud?.PrepareForExit();
        _hud?.Close();
    }
}
