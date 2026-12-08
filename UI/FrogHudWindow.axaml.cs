using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FrogHub.Models;
using FrogHub.Services;

namespace FrogHub.UI;

public partial class FrogHudWindow : Window
{
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _pomoUiTimer;
    private readonly ObservableCollection<AttachmentItem> _attachments = [];
    private readonly ObservableCollection<UniversalSearchResult> _searchResults = [];
    private readonly ObservableCollection<ClipboardEntry> _clipboardEntries = [];
    private readonly ObservableCollection<WorkspaceMode> _workspaces = [];
    private readonly ObservableCollection<ObsidianNoteRow> _obsidianNotes = [];
    private readonly ObservableCollection<ActivityLogEntry> _activityLog = [];

    private FrogConfig _config = new();
    private UniversalSearchService? _searchService;
    private ClipboardHistoryService? _clipboardService;
    private TimerService? _timerService;

    private ClipboardEntry? _toastEntry;
    private IReadOnlyList<ProposedAction> _pendingActions = [];
    private string _pendingAntigravityPrompt = string.Empty;
    private bool _isCommandCenterOpen;
    private bool _isAmbientToastOnly;
    private bool _suppressVolumeEvent;
    private bool _suppressDeactivateHide;
    private bool _allowExit;
    private DateTime _shownAtUtc = DateTime.MinValue;

    public sealed record ObsidianNoteRow(string Name, string RelativePath, string FullPath);

    public IReadOnlyList<AttachmentItem> Attachments => _attachments;

    public event Action<string, IReadOnlyList<AttachmentItem>>? QuerySubmitted;
    public event Action<IReadOnlyList<ProposedAction>>? PendingActionsConfirmed;
    public event Action<string>? AntigravityRequested;
    public event Action? StartLmStudioRequested;
    public event Action? CaptureRequested;
    public event Action? PushToTalkMousePressed;
    public event Action? PushToTalkMouseReleased;
    public event Action<WorkspaceMode>? WorkspaceActivatedRequested;
    public event Action<string>? QuickObsidianNoteRequested;
    public event Action? OpenSettingsRequested;
    public event Action<bool>? VisibilityStateChanged;

    public FrogHudWindow()
    {
        InitializeComponent();
        Icon = FrogIconFactory.CreateTrayWindowIcon(64);

        HudFrogMarkHost.Content = FrogIconFactory.CreateFrogMark(20);
        ToastFrogMarkHost.Content = FrogIconFactory.CreateFrogMark(20);

        AttachmentsControl.ItemsSource = _attachments;
        SearchResultsList.ItemsSource = _searchResults;
        ClipboardItemsControl.ItemsSource = _clipboardEntries;
        WorkspacesItems.ItemsSource = _workspaces;
        ObsidianNotesList.ItemsSource = _obsidianNotes;
        ActivityLogControl.ItemsSource = _activityLog;

        PromptInput.AddHandler(KeyDownEvent, PromptInput_TunnelKeyDown, RoutingStrategies.Tunnel);
        MicBtn.AddHandler(PointerPressedEvent, MicBtn_PointerPressed, RoutingStrategies.Tunnel);
        MicBtn.AddHandler(PointerReleasedEvent, MicBtn_PointerReleased, RoutingStrategies.Tunnel);

        AddHandler(DragDrop.DragOverEvent, OnHudDragOver);
        AddHandler(DragDrop.DropEvent, OnHudDrop);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            if (_isAmbientToastOnly)
            {
                HideHud();
            }
        };

        _pomoUiTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _pomoUiTimer.Tick += (_, _) => RefreshPomodoroVisuals();

        Deactivated += OnHudDeactivated;
        Closing += (_, e) =>
        {
            if (!_allowExit)
            {
                e.Cancel = true;
                HideHud();
            }
        };
    }

    public void InitializeServices(
        FrogConfig config,
        UniversalSearchService searchService,
        ClipboardHistoryService clipboardService,
        TimerService timerService)
    {
        _config = config;
        _searchService = searchService;
        _clipboardService = clipboardService;
        _timerService = timerService;

        RefreshConfigBoundUi();
        RefreshClipboardVault();
    }

    public void RefreshConfigBoundUi()
    {
        _workspaces.Clear();
        foreach (var ws in _config.Workspaces)
        {
            _workspaces.Add(ws);
        }

        RefreshObsidianNotes();
    }

    public void PrepareForExit() => _allowExit = true;

    public void SetSuppressDeactivateHide(bool suppress) => _suppressDeactivateHide = suppress;

    public void AddActivity(string category, string message, bool isWarning = false)
    {
        _activityLog.Insert(0, new ActivityLogEntry(DateTimeOffset.Now, category, message, isWarning));
        while (_activityLog.Count > 50)
        {
            _activityLog.RemoveAt(_activityLog.Count - 1);
        }
    }

    public void ShowAmbientClipboardToast(ClipboardEntry entry, int durationSeconds)
    {
        if (IsVisible && !_isAmbientToastOnly)
        {
            return;
        }

        _toastEntry = entry;
        _isAmbientToastOnly = true;
        ToastPreviewText.Text = entry.Preview;

        AmbientToastPanel.IsVisible = true;
        HudShell.IsVisible = false;

        ShowAtTopCenter(activateFocus: false);
        _toastTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(durationSeconds, 2, 12));
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    public void ShowExpanded(bool activateFocus, bool openCommandCenter = false, string? statusMessage = null)
    {
        _toastTimer.Stop();
        _isAmbientToastOnly = false;
        AmbientToastPanel.IsVisible = false;
        HudShell.IsVisible = true;

        SetCommandCenterOpen(openCommandCenter || _isCommandCenterOpen);

        if (!string.IsNullOrWhiteSpace(statusMessage))
        {
            StatusLabel.Text = statusMessage;
        }

        RefreshClipboardVault();
        RefreshPomodoroVisuals();
        SyncVolumeSlider();
        if (!_pomoUiTimer.IsEnabled)
        {
            _pomoUiTimer.Start();
        }

        ShowAtTopCenter(activateFocus);
        if (activateFocus)
        {
            Dispatcher.UIThread.Post(() =>
            {
                PromptInput.Focus();
                PromptInput.SelectAll();
            }, DispatcherPriority.Input);
        }
    }

    public void SetCommandCenterOpen(bool open)
    {
        _isCommandCenterOpen = open;
        CommandCenterPanel.IsVisible = open;
        HudShell.Width = open ? 860 : 750;
        CmdCenterToggleBtn.Content = open ? "COMPACT ▴" : "CMD CENTER ▾";
        if (open)
        {
            RefreshObsidianNotes();
            RefreshClipboardVault();
            SyncVolumeSlider();
        }

        if (IsVisible && !_isAmbientToastOnly)
        {
            Dispatcher.UIThread.Post(RepositionTopCenter, DispatcherPriority.Render);
        }
    }

    public void HideHud()
    {
        _toastTimer.Stop();
        _pomoUiTimer.Stop();
        _isAmbientToastOnly = false;
        Hide();
        VisibilityStateChanged?.Invoke(false);
    }

    public void SetVisualState(HudVisualState state, string statusText)
    {
        StatusLabel.Text = statusText;
        StatusPulseBadge.BorderBrush = state switch
        {
            HudVisualState.Listening => new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)),
            HudVisualState.Thinking => new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
            HudVisualState.ApprovalRequired => new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)),
            HudVisualState.Error => new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)),
            _ => new SolidColorBrush(Color.FromArgb(0x66, 0x34, 0xD3, 0x99))
        };
    }

    public void UpdateTelemetry(SystemTelemetrySnapshot snap, bool? lmOnline = null, string? lmModel = null)
    {
        CpuPillText.Text = $"CPU {snap.CpuPercent:0}%";
        RamPillText.Text = $"RAM {snap.RamPercent:0}%";
        BatteryPillBorder.IsVisible = snap.HasBattery;
        BatteryPillText.Text = snap.IsCharging ? $"BAT {snap.BatteryPercent}%⚡" : $"BAT {snap.BatteryPercent}%";

        CpuGaugeValue.Text = $"{snap.CpuPercent:0}%";
        CpuArcPath.Data = CreateGaugeArc(34, 34, 29, snap.CpuPercent / 100.0);

        RamGaugeValue.Text = $"{snap.RamPercent:0}%";
        RamGaugeSub.Text = $"RAM {snap.RamUsedGb:0.0}/{snap.RamTotalGb:0}G";
        RamArcPath.Data = CreateGaugeArc(34, 34, 29, snap.RamPercent / 100.0);

        if (snap.HasBattery)
        {
            BatGaugeValue.Text = $"{snap.BatteryPercent}%";
            BatGaugeSub.Text = snap.IsCharging ? "EN CHARGE" : "BATTERIE";
            BatArcPath.Data = CreateGaugeArc(34, 34, 29, snap.BatteryPercent / 100.0);
        }
        else
        {
            BatGaugeValue.Text = "AC";
            BatGaugeSub.Text = "SECTEUR";
            BatArcPath.Data = CreateGaugeArc(34, 34, 29, 1.0);
        }

        if (lmOnline.HasValue)
        {
            if (lmOnline.Value)
            {
                var shortModel = string.IsNullOrWhiteSpace(lmModel) ? "ON" : (lmModel.Length > 14 ? lmModel[..14] : lmModel);
                LmStatusBtn.Content = $"LM: {shortModel}";
                LmStatusBtn.Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));
            }
            else
            {
                LmStatusBtn.Content = "LM: OFF";
                LmStatusBtn.Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xD3, 0x4D));
            }
        }
    }

    public void AddAttachment(AttachmentItem item)
    {
        _attachments.Add(item);
        AttachmentsControl.IsVisible = _attachments.Count > 0;
    }

    public void ClearAttachments()
    {
        _attachments.Clear();
        AttachmentsControl.IsVisible = false;
    }

    public void DisplayResponse(AssistantResponse response)
    {
        ResponseTextBox.Text = response.Reply;
        ResponsePanel.IsVisible = !string.IsNullOrWhiteSpace(response.Reply);

        var pending = response.Actions.Where(a => a.RequiresConfirmation).ToList();
        _pendingActions = pending;
        _pendingAntigravityPrompt = !string.IsNullOrWhiteSpace(response.AntigravityPrompt)
            ? response.AntigravityPrompt
            : (PromptInput.Text ?? string.Empty).Trim();

        var showApproval = pending.Count > 0 || response.EscalateToAntigravity;
        ApprovalPanel.IsVisible = showApproval;
        ConfirmActionsBtn.IsVisible = pending.Count > 0;
        AntigravityBtn.IsVisible = response.EscalateToAntigravity;

        if (pending.Count > 0)
        {
            ApprovalHeaderText.Text = "FILE D'APPROBATION // CONFIRMATION REQUISE";
            ApprovalSummaryText.Text = string.Join("\n", pending.Select(p => $"• [{p.Type}] {p.Summary}"));
            SetVisualState(HudVisualState.ApprovalRequired, "Approbation utilisateur requise.");
        }
        else if (response.EscalateToAntigravity)
        {
            ApprovalHeaderText.Text = "ESCALADE // ANTIGRAVITY RECOMMANDÉ";
            ApprovalSummaryText.Text = "Le prompt autonome est prêt à être copié et envoyé à Antigravity.";
            SetVisualState(HudVisualState.ApprovalRequired, "Prêt pour Antigravity.");
        }
        else
        {
            SetVisualState(HudVisualState.Idle, "Prêt.");
        }

        if (IsVisible && !_isAmbientToastOnly)
        {
            Dispatcher.UIThread.Post(RepositionTopCenter, DispatcherPriority.Render);
        }
    }

    public void AppendReplyNote(string note)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            return;
        }

        ResponseTextBox.Text = string.IsNullOrWhiteSpace(ResponseTextBox.Text)
            ? note
            : $"{ResponseTextBox.Text}\n\n{note}";
        ResponsePanel.IsVisible = true;
    }

    public void RefreshClipboardVault()
    {
        if (_clipboardService is null)
        {
            return;
        }

        _clipboardEntries.Clear();
        foreach (var entry in _clipboardService.GetEntries())
        {
            _clipboardEntries.Add(entry);
        }
    }

    public void RefreshObsidianNotes()
    {
        if (_searchService is null)
        {
            return;
        }

        _obsidianNotes.Clear();
        foreach (var note in _searchService.GetObsidianNotes(_config).Take(40))
        {
            _obsidianNotes.Add(new ObsidianNoteRow(note.Name, note.RelativePath, note.FullPath));
        }
    }

    private void RefreshPomodoroVisuals()
    {
        if (_timerService is null)
        {
            return;
        }

        var (active, paused, rem, total, _) = _timerService.GetPomodoroStatus();
        if (!active)
        {
            PomoPillBorder.IsVisible = false;
            PomoGaugeValue.Text = "PRÊT";
            PomoArcPath.Data = CreateGaugeArc(34, 34, 29, 0.0);
            return;
        }

        var span = TimeSpan.FromSeconds(rem);
        var formatted = span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes:00}:{span.Seconds:00}";

        PomoPillBorder.IsVisible = true;
        PomoPillText.Text = paused ? $"⏸ {formatted}" : $"⏱ {formatted}";
        PomoGaugeValue.Text = formatted;
        var ratio = total > 0 ? Math.Clamp((double)rem / total, 0.0, 1.0) : 0.0;
        PomoArcPath.Data = CreateGaugeArc(34, 34, 29, ratio);
    }

    private void SyncVolumeSlider()
    {
        var vol = ActionExecutor.TryGetMasterVolumePercent();
        if (vol.HasValue)
        {
            _suppressVolumeEvent = true;
            VolumeSlider.Value = vol.Value;
            VolumeLabel.Text = $"{vol.Value}%";
            _suppressVolumeEvent = false;
        }
    }

    private void UpdateSearchSuggestions()
    {
        var query = PromptInput.Text ?? string.Empty;

        _searchResults.Clear();
        if (_searchService is null || string.IsNullOrWhiteSpace(query))
        {
            SearchResultsPanel.IsVisible = false;
            return;
        }

        foreach (var hit in _searchService.Search(_config, query, maxResults: 7))
        {
            _searchResults.Add(hit);
        }

        SearchResultsPanel.IsVisible = _searchResults.Count > 0;
        SearchResultsList.SelectedIndex = _searchResults.Count > 0 && query.TrimStart().StartsWith('=') ? 0 : -1;
    }

    private bool TryExecuteSearchSelection(UniversalSearchResult? item)
    {
        if (item is null)
        {
            return false;
        }

        switch (item.Kind)
        {
            case UniversalSearchKind.Calculator:
                _clipboardService?.SetSystemClipboardText(item.Payload);
                AppendReplyNote($"Calcul : {item.Title} (copié).");
                AddActivity("CALC", $"{(PromptInput.Text ?? string.Empty).Trim()} = {item.Payload}");
                SearchResultsPanel.IsVisible = false;
                return true;

            case UniversalSearchKind.App when item.AppItem is not null:
                AppLauncher.LaunchOrFocus(item.AppItem);
                AddActivity("APP", $"Ouvert : {item.AppItem.Name}");
                HideHud();
                return true;

            case UniversalSearchKind.Workspace when item.Workspace is not null:
                WorkspaceActivatedRequested?.Invoke(item.Workspace);
                SearchResultsPanel.IsVisible = false;
                return true;

            case UniversalSearchKind.ObsidianNote:
                AppLauncher.OpenObsidianFile(_config, item.Payload);
                AddActivity("OBSIDIAN", $"Ouvert : {item.Title}");
                HideHud();
                return true;

            case UniversalSearchKind.Command:
                ExecuteBuiltInCommand(item.Payload);
                SearchResultsPanel.IsVisible = false;
                return true;

            default:
                return false;
        }
    }

    private void ExecuteBuiltInCommand(string commandId)
    {
        switch (commandId)
        {
            case "cmd_center":
                SetCommandCenterOpen(!_isCommandCenterOpen);
                break;
            case "pomodoro_25":
                _timerService?.StartPomodoro(25);
                RefreshPomodoroVisuals();
                AddActivity("POMODORO", "Session 25m démarrée.");
                break;
            case "capture":
                CaptureRequested?.Invoke();
                break;
            case "lmstudio_start":
                StartLmStudioRequested?.Invoke();
                break;
            case "antigravity":
                AntigravityRequested?.Invoke(_pendingAntigravityPrompt);
                break;
            case "settings":
                OpenSettingsRequested?.Invoke();
                break;
        }
    }

    private void SubmitPrompt()
    {
        if (SearchResultsList.SelectedItem is UniversalSearchResult selected)
        {
            TryExecuteSearchSelection(selected);
            return;
        }

        var text = (PromptInput.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(text) && _attachments.Count == 0)
        {
            return;
        }

        SearchResultsPanel.IsVisible = false;
        var currentAttachments = _attachments.ToList();
        AddActivity("PROMPT", string.IsNullOrWhiteSpace(text) ? $"({currentAttachments.Count} pièce(s) jointe(s))" : text);
        QuerySubmitted?.Invoke(text, currentAttachments);
    }

    private void ShowAtTopCenter(bool activateFocus)
    {
        _shownAtUtc = DateTime.UtcNow;
        ShowActivated = activateFocus;
        Show();
        RepositionTopCenter();

        if (OperatingSystem.IsWindows())
        {
            var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (hwnd != IntPtr.Zero)
            {
                SetWindowNoActivateWindows(hwnd, !activateFocus);
                if (activateFocus)
                {
                    ForceForegroundWindows(hwnd);
                }
            }
        }
        else if (activateFocus)
        {
            Activate();
        }

        VisibilityStateChanged?.Invoke(true);
    }

    private void RepositionTopCenter()
    {
        var screen = Screens.Primary ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
        if (OperatingSystem.IsWindows() && NativeMethods.GetCursorPos(out var pt))
        {
            screen = Screens.ScreenFromPoint(new PixelPoint(pt.x, pt.y)) ?? screen;
        }

        if (screen is null)
        {
            return;
        }

        var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
        var work = screen.WorkingArea;
        var expectedDipWidth = HudShell.IsVisible ? (HudShell.Width + 28) : 520;
        var winWidthDip = Bounds.Width > 10 ? Bounds.Width : expectedDipWidth;
        var winWidthPx = (int)Math.Round(winWidthDip * scale);

        var leftPx = work.X + Math.Max(0, (work.Width - winWidthPx) / 2);
        var topPx = work.Y + (int)Math.Round(10 * scale);
        Position = new PixelPoint(leftPx, topPx);
    }

    private static void SetWindowNoActivateWindows(IntPtr hwnd, bool noActivate)
    {
        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW;
        if (noActivate) exStyle |= NativeMethods.WS_EX_NOACTIVATE;
        else exStyle &= ~NativeMethods.WS_EX_NOACTIVATE;

        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED | NativeMethods.SWP_SHOWWINDOW);
    }

    private static void ForceForegroundWindows(IntPtr hwnd)
    {
        var fg = NativeMethods.GetForegroundWindow();
        var fgThread = fg != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(fg, out _) : 0;
        var curThread = NativeMethods.GetCurrentThreadId();
        var attached = false;
        try
        {
            if (fgThread != 0 && fgThread != curThread)
            {
                attached = NativeMethods.AttachThreadInput(curThread, fgThread, true);
            }

            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);
            NativeMethods.BringWindowToTop(hwnd);
            NativeMethods.SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                NativeMethods.AttachThreadInput(curThread, fgThread, false);
            }
        }
    }

    private static Geometry CreateGaugeArc(double cx, double cy, double radius, double ratio)
    {
        var clamped = Math.Clamp(ratio, 0.0, 1.0);
        if (clamped <= 0.001)
        {
            return new PathGeometry();
        }

        if (clamped >= 0.999)
        {
            return new EllipseGeometry(new Rect(cx - radius, cy - radius, radius * 2, radius * 2));
        }

        var startDeg = -90.0;
        var sweepDeg = clamped * 360.0;
        var endDeg = startDeg + sweepDeg;

        var sRad = startDeg * Math.PI / 180.0;
        var eRad = endDeg * Math.PI / 180.0;
        var p1 = new Point(cx + (radius * Math.Cos(sRad)), cy + (radius * Math.Sin(sRad)));
        var p2 = new Point(cx + (radius * Math.Cos(eRad)), cy + (radius * Math.Sin(eRad)));

        var fig = new PathFigure { StartPoint = p1, IsClosed = false, IsFilled = false };
        fig.Segments!.Add(new ArcSegment
        {
            Point = p2,
            Size = new Size(radius, radius),
            IsLargeArc = sweepDeg > 180.0,
            SweepDirection = SweepDirection.Clockwise
        });

        var pg = new PathGeometry();
        pg.Figures!.Add(fig);
        return pg;
    }

    // --- Event Handlers ---

    private void OnHudDeactivated(object? sender, EventArgs e)
    {
        if (_isAmbientToastOnly || _suppressDeactivateHide)
        {
            return;
        }

        if ((DateTime.UtcNow - _shownAtUtc).TotalMilliseconds < 350)
        {
            return;
        }

        HideHud();
    }

    private void OnHudDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(DataFormats.Files) || e.Data.Contains(DataFormats.Text)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnHudDrop(object? sender, DragEventArgs e)
    {
        if (e.Data.GetFiles() is { } files)
        {
            var localPaths = files
                .Select(f => f.TryGetLocalPath())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Cast<string>()
                .Take(4)
                .ToList();

            if (localPaths.Count > 0)
            {
                foreach (var file in localPaths)
                {
                    AddDroppedFile(file);
                }

                ShowExpanded(activateFocus: true, statusMessage: $"{localPaths.Count} fichier(s) joint(s).");
                return;
            }
        }

        if (e.Data.GetText() is { Length: > 0 } txt)
        {
            AddAttachment(new AttachmentItem
            {
                Kind = AttachmentKind.ClipboardText,
                DisplayName = "Texte déposé",
                TextContent = txt
            });
            ShowExpanded(activateFocus: true);
        }
    }

    private void AddDroppedFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp")
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                AddAttachment(new AttachmentItem
                {
                    Kind = AttachmentKind.Image,
                    DisplayName = Path.GetFileName(path),
                    FilePath = path,
                    ImagePngBytes = bytes
                });
                return;
            }
            catch
            {
                // Fall back to file attachment.
            }
        }

        string? preview = null;
        try
        {
            if (new FileInfo(path).Length < 256 * 1024)
            {
                preview = File.ReadAllText(path);
            }
        }
        catch
        {
            // Ignore binary/unreadable file preview.
        }

        AddAttachment(new AttachmentItem
        {
            Kind = AttachmentKind.File,
            DisplayName = Path.GetFileName(path),
            FilePath = path,
            TextContent = preview
        });
    }

    private void PromptInput_TextChanged(object? sender, TextChangedEventArgs e) => UpdateSearchSuggestions();

    private void PromptInput_TunnelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HideHud();
            e.Handled = true;
        }
        else if (e.Key == Key.Tab)
        {
            SetCommandCenterOpen(!_isCommandCenterOpen);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && SearchResultsPanel.IsVisible && _searchResults.Count > 0)
        {
            SearchResultsList.SelectedIndex = Math.Min(_searchResults.Count - 1, SearchResultsList.SelectedIndex + 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && SearchResultsPanel.IsVisible && _searchResults.Count > 0)
        {
            SearchResultsList.SelectedIndex = Math.Max(-1, SearchResultsList.SelectedIndex - 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            SubmitPrompt();
            e.Handled = true;
        }
    }

    private void SearchResultsList_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (SearchResultsList.SelectedItem is UniversalSearchResult hit)
        {
            TryExecuteSearchSelection(hit);
        }
    }

    private void SearchResultsList_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SearchResultsList.SelectedItem is UniversalSearchResult hit)
        {
            TryExecuteSearchSelection(hit);
            e.Handled = true;
        }
    }

    private void SendBtn_Click(object? sender, RoutedEventArgs e) => SubmitPrompt();
    private void CaptureBtn_Click(object? sender, RoutedEventArgs e) => CaptureRequested?.Invoke();

    private void MicBtn_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(MicBtn).Properties.IsLeftButtonPressed)
        {
            e.Pointer.Capture(MicBtn);
            PushToTalkMousePressed?.Invoke();
        }
    }

    private void MicBtn_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);
        PushToTalkMouseReleased?.Invoke();
    }

    private void LmStatusBtn_Click(object? sender, RoutedEventArgs e) => StartLmStudioRequested?.Invoke();
    private void CmdCenterToggleBtn_Click(object? sender, RoutedEventArgs e) => SetCommandCenterOpen(!_isCommandCenterOpen);
    private void SettingsBtn_Click(object? sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke();
    private void CloseBtn_Click(object? sender, RoutedEventArgs e) => HideHud();

    private void RemoveAttachmentBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AttachmentItem item })
        {
            _attachments.Remove(item);
            AttachmentsControl.IsVisible = _attachments.Count > 0;
        }
    }

    private void ConfirmActionsBtn_Click(object? sender, RoutedEventArgs e)
    {
        var actions = _pendingActions;
        _pendingActions = [];
        ApprovalPanel.IsVisible = false;
        if (actions.Count > 0)
        {
            PendingActionsConfirmed?.Invoke(actions);
        }
    }

    private void AntigravityBtn_Click(object? sender, RoutedEventArgs e)
    {
        ApprovalPanel.IsVisible = false;
        AntigravityRequested?.Invoke(_pendingAntigravityPrompt);
    }

    private void DismissApprovalBtn_Click(object? sender, RoutedEventArgs e)
    {
        _pendingActions = [];
        ApprovalPanel.IsVisible = false;
        SetVisualState(HudVisualState.Idle, "Prêt.");
    }

    private void ToastAskBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_toastEntry is null) return;
        AddAttachment(new AttachmentItem
        {
            Kind = AttachmentKind.ClipboardText,
            DisplayName = "Presse-papiers",
            TextContent = _toastEntry.Text
        });
        ShowExpanded(activateFocus: true, statusMessage: "Texte joint — pose ta question");
    }

    private void ToastNoteBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_toastEntry is null) return;
        QuickObsidianNoteRequested?.Invoke(_toastEntry.Text);
        HideHud();
    }

    private void ToastCloseBtn_Click(object? sender, RoutedEventArgs e) => HideHud();

    private void Pomo25Btn_Click(object? sender, RoutedEventArgs e)
    {
        _timerService?.StartPomodoro(25);
        RefreshPomodoroVisuals();
        AddActivity("POMODORO", "Session 25m démarrée.");
    }

    private void Pomo5Btn_Click(object? sender, RoutedEventArgs e)
    {
        _timerService?.StartPomodoro(5, "Pause 5m");
        RefreshPomodoroVisuals();
        AddActivity("POMODORO", "Pause 5m démarrée.");
    }

    private void PomoPauseBtn_Click(object? sender, RoutedEventArgs e)
    {
        _timerService?.TogglePausePomodoro();
        RefreshPomodoroVisuals();
    }

    private void PomoStopBtn_Click(object? sender, RoutedEventArgs e)
    {
        _timerService?.StopPomodoro();
        RefreshPomodoroVisuals();
    }

    private void SwitchTab(int index)
    {
        TabModesPanel.IsVisible = index == 0;
        TabClipPanel.IsVisible = index == 1;
        TabObsidianPanel.IsVisible = index == 2;
        TabLogPanel.IsVisible = index == 3;

        SetTabButtonActive(TabModesBtn, index == 0);
        SetTabButtonActive(TabClipBtn, index == 1);
        SetTabButtonActive(TabObsidianBtn, index == 2);
        SetTabButtonActive(TabLogBtn, index == 3);
    }

    private static void SetTabButtonActive(Button btn, bool active)
    {
        btn.Classes.Set("primary", active);
        btn.Classes.Set("hud", !active);
    }

    private void TabModesBtn_Click(object? sender, RoutedEventArgs e) => SwitchTab(0);
    private void TabClipBtn_Click(object? sender, RoutedEventArgs e) { RefreshClipboardVault(); SwitchTab(1); }
    private void TabObsidianBtn_Click(object? sender, RoutedEventArgs e) { RefreshObsidianNotes(); SwitchTab(2); }
    private void TabLogBtn_Click(object? sender, RoutedEventArgs e) => SwitchTab(3);

    private void WorkspaceCard_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: WorkspaceMode ws })
        {
            WorkspaceActivatedRequested?.Invoke(ws);
        }
    }

    private void MediaPrevBtn_Click(object? sender, RoutedEventArgs e) => ActionExecutor.ExecuteMediaCommand("previous");
    private void MediaPlayBtn_Click(object? sender, RoutedEventArgs e) => ActionExecutor.ExecuteMediaCommand("play_pause");
    private void MediaNextBtn_Click(object? sender, RoutedEventArgs e) => ActionExecutor.ExecuteMediaCommand("next");
    private void MediaMuteBtn_Click(object? sender, RoutedEventArgs e) => ActionExecutor.ExecuteMediaCommand("mute");

    private void VolumeSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressVolumeEvent) return;
        var v = (int)Math.Round(e.NewValue);
        VolumeLabel.Text = $"{v}%";
        ActionExecutor.ExecuteMediaCommand("set_volume", v.ToString());
    }

    private void ClearClipboardBtn_Click(object? sender, RoutedEventArgs e) => _clipboardService?.ClearUnpinned();

    private void ClipPinBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ClipboardEntry entry })
        {
            _clipboardService?.TogglePin(entry.Id);
        }
    }

    private void ClipCopyBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ClipboardEntry entry })
        {
            _clipboardService?.SetSystemClipboardText(entry.Text);
            SetVisualState(HudVisualState.Idle, "Copié depuis le coffre F.R.O.G.");
        }
    }

    private void ClipAskBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ClipboardEntry entry })
        {
            AddAttachment(new AttachmentItem
            {
                Kind = AttachmentKind.ClipboardText,
                DisplayName = "Presse-papiers",
                TextContent = entry.Text
            });
            PromptInput.Focus();
        }
    }

    private void ClipNoteBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ClipboardEntry entry })
        {
            QuickObsidianNoteRequested?.Invoke(entry.Text);
        }
    }

    private void ClipDelBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ClipboardEntry entry })
        {
            _clipboardService?.Delete(entry.Id);
        }
    }

    private void QuickObsidianSendBtn_Click(object? sender, RoutedEventArgs e)
    {
        var text = (QuickObsidianInput.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(text)) return;
        QuickObsidianInput.Clear();
        QuickObsidianNoteRequested?.Invoke(text);
    }

    private void ObsidianNotesList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ObsidianNotesList.SelectedItem is ObsidianNoteRow row)
        {
            AppLauncher.OpenObsidianFile(_config, row.FullPath);
            AddActivity("OBSIDIAN", $"Ouvert : {row.Name}");
        }
    }
}
