using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using FrogHub.Models;
using FrogHub.Services;
using FrogHub.UI;

using WpfApplication = System.Windows.Application;
using WpfClipboard = System.Windows.Clipboard;
using WpfMessageBox = System.Windows.MessageBox;

namespace FrogHub;

public partial class App : WpfApplication
{
    private const string SingleInstanceMutexName = @"Local\FrogHub_SingleInstance_Mutex";
    private const string ShowHudEventName = @"Local\FrogHub_ShowHud_Event";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showHudEvent;
    private RegisteredWaitHandle? _showHudWaitHandle;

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

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instanceMutex = new Mutex(true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            TrySignalExistingInstance();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Logger.Error("Unhandled Dispatcher exception", args.Exception);
            args.Handled = true;
        };
        SessionEnding += (_, _) => ShutdownApp();

        var launchedAtStartup = e.Args.Any(a => string.Equals(a, "--startup", StringComparison.OrdinalIgnoreCase));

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
        _telemetryService = new SystemTelemetryService(Dispatcher);

        _radialWindow = new RadialWindow();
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
                Dispatcher.BeginInvoke(() => _hud.ShowAmbientClipboardToast(entry, _config.AmbientToastSeconds));
            }
        };
        _clipboardService.HistoryChanged += () => Dispatcher.BeginInvoke(() => _hud?.RefreshClipboardVault());

        _inputService = new UnifiedInputService(Dispatcher)
        {
            IsPointInsideRadialMenu = (x, y) => _radialWindow.IsPointInsideMenuBounds(x, y)
        };
        _inputService.UpdateConfig(_config);
        WireInputEvents();
        _inputService.Start();

        _tray = new TrayManager(_config);
        WireTrayEvents();

        RegisterIpcShowEvent();

        _hud.AddActivity("SYS", "F.R.O.G. initialisé (Roue + Command Center prêts).");
        Logger.Info("F.R.O.G. started cleanly.");

        if (!launchedAtStartup)
        {
            OpenHudExpanded(openCommandCenter: false, statusMessage: "F.R.O.G. en ligne · Tab = Command Center · Clic molette = Roue");
        }
    }

    private void WireHudEvents()
    {
        if (_hud is null) return;

        _hud.IsVisibleChanged += (_, _) =>
        {
            if (_hud.IsVisible)
            {
                _telemetryService?.Start();
            }
            else
            {
                _telemetryService?.Stop();
            }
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

        _inputService.TextHudTriggered += () => OpenHudExpanded(openCommandCenter: false);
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
        if (!NativeMethods.GetCursorPos(out var pt)) return;
        var sid = _inputService.ForceOpenRadialFromUi();
        OnRadialOpenRequested(pt.x, pt.y, sid);
    }

    private void CycleWheel(int step)
    {
        if (_config.Wheels.Count <= 1 || _radialWindow is null) return;
        _currentWheelIndex = ((_currentWheelIndex + step) % _config.Wheels.Count + _config.Wheels.Count) % _config.Wheels.Count;
        var wheel = _config.Wheels[_currentWheelIndex];
        NativeMethods.GetCursorPos(out var cur);
        _radialWindow.SwitchWheel(wheel.Name, _currentWheelIndex, _config.Wheels.Count, wheel.Items, cur.x, cur.y);
    }

    private void OnRadialMiddleReleased()
    {
        if (_config.RadialTriggerMode != TriggerMode.Hold || _radialWindow is null) return;
        if (NativeMethods.GetCursorPos(out var cur) && _radialWindow.IsPointInsideCenterHub(cur.x, cur.y))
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
        _ = Dispatcher.BeginInvoke(() => _hud?.UpdateTelemetry(snap, online, model));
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

    private void OnCaptureTriggered()
    {
        if (_hud is null || _isCaptureOverlayOpen) return;
        _isCaptureOverlayOpen = true;
        var wasVisible = _hud.IsVisible;
        if (wasVisible) _hud.HideHud();

        try
        {
            var overlay = new CaptureOverlayWindow();
            var ok = overlay.ShowDialog() == true;
            if (ok && overlay.CapturedPixelRect is { } rect)
            {
                var captured = ScreenCaptureService.CaptureRegion(rect);
                if (captured is not null)
                {
                    _hud.AddAttachment(captured);
                    _hud.AddActivity("VISION", captured.DisplayName);
                    _hud.ShowExpanded(activateFocus: true, statusMessage: "Capture jointe — pose ta question");
                    return;
                }
            }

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
                var progress = new Progress<string>(msg => _hud.SetVisualState(HudVisualState.Thinking, msg));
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

    private void OpenSettingsDialog()
    {
        _hud?.SetSuppressDeactivateHide(true);
        try
        {
            var dlg = new SettingsWindow(_config);
            if (dlg.ShowDialog() == true && dlg.SavedConfig is { } updated)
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
        Dispatcher.BeginInvoke(() =>
        {
            _tray?.ShowBalloon("F.R.O.G. · Minuteur terminé", entry.Label);
            _hud?.AddActivity("TIMER", $"Terminé : {entry.Label}");
            _tts?.SpeakAsync(_config, $"Temps écoulé : {entry.Label}.");
        });
    }

    private void CopyToClipboard(string text)
    {
        void DoSet()
        {
            _clipboardService?.SuppressNext(text);
            WpfClipboard.SetText(text);
        }

        if (Dispatcher.CheckAccess()) DoSet();
        else Dispatcher.Invoke(DoSet);
    }

    private void RegisterIpcShowEvent()
    {
        try
        {
            _showHudEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowHudEventName);
            _showHudWaitHandle = ThreadPool.RegisterWaitForSingleObject(
                _showHudEvent,
                (_, timedOut) =>
                {
                    if (!timedOut)
                    {
                        Dispatcher.BeginInvoke(() => OpenHudExpanded(openCommandCenter: false, statusMessage: "F.R.O.G. prêt"));
                    }
                },
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to register F.R.O.G. IPC event", ex);
        }
    }

    private static void TrySignalExistingInstance()
    {
        try
        {
            using var ev = EventWaitHandle.OpenExisting(ShowHudEventName);
            ev.Set();
        }
        catch
        {
            // Ignore.
        }
    }

    private static void OpenFileWithShell(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            else
            {
                WpfMessageBox.Show($"Fichier introuvable : {path}", "F.R.O.G.");
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to open '{path}'", ex);
        }
    }

    private void ShutdownApp()
    {
        _queryCts?.Cancel();
        _queryCts?.Dispose();
        _showHudWaitHandle?.Unregister(null);
        _showHudEvent?.Dispose();

        _inputService?.Dispose();
        _telemetryService?.Dispose();
        _clipboardService?.Dispose();
        _timerService?.Dispose();
        _audioCapture?.Dispose();
        _whisperStt?.Dispose();
        _tts?.Dispose();
        _lmClient?.Dispose();
        _tray?.Dispose();

        _radialWindow?.Close();
        _hud?.PrepareForExit();
        _hud?.Close();

        _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        Shutdown();
    }
}
