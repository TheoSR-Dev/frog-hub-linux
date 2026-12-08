using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FrogHub.Models;
using FrogHub.Services;

using WpfClipboard = System.Windows.Clipboard;
using WpfDataFormats = System.Windows.DataFormats;
using WpfDragEventArgs = System.Windows.DragEventArgs;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;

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

    public FrogHudWindow()
    {
        InitializeComponent();

        HudFrogMarkHost.Content = FrogIconFactory.CreateFrogMark(20);
        ToastFrogMarkHost.Content = FrogIconFactory.CreateFrogMark(20);

        AttachmentsControl.ItemsSource = _attachments;
        SearchResultsList.ItemsSource = _searchResults;
        ClipboardItemsControl.ItemsSource = _clipboardEntries;
        WorkspacesItems.ItemsSource = _workspaces;
        ObsidianNotesList.ItemsSource = _obsidianNotes;
        ActivityLogControl.ItemsSource = _activityLog;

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

        Drop += OnHudDrop;
        DragOver += OnHudDragOver;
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

        AmbientToastPanel.Visibility = Visibility.Visible;
        HudShell.Visibility = Visibility.Collapsed;

        ShowAtTopCenter(activateFocus: false);
        _toastTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(durationSeconds, 2, 12));
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    public void ShowExpanded(bool activateFocus, bool openCommandCenter = false, string? statusMessage = null)
    {
        _toastTimer.Stop();
        _isAmbientToastOnly = false;
        AmbientToastPanel.Visibility = Visibility.Collapsed;
        HudShell.Visibility = Visibility.Visible;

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
            PromptInput.Focus();
            Keyboard.Focus(PromptInput);
            PromptInput.SelectAll();
        }
    }

    public void SetCommandCenterOpen(bool open)
    {
        _isCommandCenterOpen = open;
        CommandCenterPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        HudShell.Width = open ? 860 : 740;
        CmdCenterToggleBtn.Content = open ? "COMPACT ▴" : "CMD CENTER ▾";
        if (open)
        {
            RefreshObsidianNotes();
            RefreshClipboardVault();
            SyncVolumeSlider();
        }

        if (IsVisible && !_isAmbientToastOnly)
        {
            RepositionTopCenter();
        }
    }

    public void HideHud()
    {
        _toastTimer.Stop();
        _pomoUiTimer.Stop();
        _isAmbientToastOnly = false;
        Hide();
    }

    public void SetVisualState(HudVisualState state, string statusText)
    {
        StatusLabel.Text = statusText;
        StatusPulseBadge.BorderBrush = state switch
        {
            HudVisualState.Listening => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEF, 0x44, 0x44)),
            HudVisualState.Thinking => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x38, 0xBD, 0xF8)),
            HudVisualState.ApprovalRequired => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF5, 0x9E, 0x0B)),
            HudVisualState.Error => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEF, 0x44, 0x44)),
            _ => new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x66, 0x34, 0xD3, 0x99))
        };
    }

    public void UpdateTelemetry(SystemTelemetrySnapshot snap, bool? lmOnline = null, string? lmModel = null)
    {
        CpuPillText.Text = $"CPU {snap.CpuPercent:0}%";
        RamPillText.Text = $"RAM {snap.RamPercent:0}%";
        BatteryPillBorder.Visibility = snap.HasBattery ? Visibility.Visible : Visibility.Collapsed;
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
                LmStatusBtn.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x34, 0xD3, 0x99));
            }
            else
            {
                LmStatusBtn.Content = "LM: OFF";
                LmStatusBtn.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFC, 0xD3, 0x4D));
            }
        }
    }

    public void AddAttachment(AttachmentItem item)
    {
        _attachments.Add(item);
        AttachmentsControl.Visibility = _attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ClearAttachments()
    {
        _attachments.Clear();
        AttachmentsControl.Visibility = Visibility.Collapsed;
    }

    public void DisplayResponse(AssistantResponse response)
    {
        ResponseTextBox.Text = response.Reply;
        ResponsePanel.Visibility = string.IsNullOrWhiteSpace(response.Reply) ? Visibility.Collapsed : Visibility.Visible;

        var pending = response.Actions.Where(a => a.RequiresConfirmation).ToList();
        _pendingActions = pending;
        _pendingAntigravityPrompt = !string.IsNullOrWhiteSpace(response.AntigravityPrompt)
            ? response.AntigravityPrompt
            : PromptInput.Text.Trim();

        var showApproval = pending.Count > 0 || response.EscalateToAntigravity;
        ApprovalPanel.Visibility = showApproval ? Visibility.Visible : Visibility.Collapsed;
        ConfirmActionsBtn.Visibility = pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AntigravityBtn.Visibility = response.EscalateToAntigravity ? Visibility.Visible : Visibility.Collapsed;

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
            RepositionTopCenter();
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
        ResponsePanel.Visibility = Visibility.Visible;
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
            PomoPillBorder.Visibility = Visibility.Collapsed;
            PomoGaugeValue.Text = "PRÊT";
            PomoArcPath.Data = CreateGaugeArc(34, 34, 29, 0.0);
            return;
        }

        var span = TimeSpan.FromSeconds(rem);
        var formatted = span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes:00}:{span.Seconds:00}";

        PomoPillBorder.Visibility = Visibility.Visible;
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
        var query = PromptInput.Text;
        InputPlaceholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;

        _searchResults.Clear();
        if (_searchService is null || string.IsNullOrWhiteSpace(query))
        {
            SearchResultsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        foreach (var hit in _searchService.Search(_config, query, maxResults: 7))
        {
            _searchResults.Add(hit);
        }

        SearchResultsPanel.Visibility = _searchResults.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_searchResults.Count > 0 && query.TrimStart().StartsWith('='))
        {
            SearchResultsList.SelectedIndex = 0;
        }
        else
        {
            SearchResultsList.SelectedIndex = -1;
        }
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
                _clipboardService?.SuppressNext(item.Payload);
                WpfClipboard.SetText(item.Payload);
                AppendReplyNote($"Calcul : {item.Title} (copié).");
                AddActivity("CALC", $"{PromptInput.Text.Trim()} = {item.Payload}");
                SearchResultsPanel.Visibility = Visibility.Collapsed;
                return true;

            case UniversalSearchKind.App when item.AppItem is not null:
                AppLauncher.LaunchOrFocus(item.AppItem);
                AddActivity("APP", $"Ouvert : {item.AppItem.Name}");
                HideHud();
                return true;

            case UniversalSearchKind.Workspace when item.Workspace is not null:
                WorkspaceActivatedRequested?.Invoke(item.Workspace);
                SearchResultsPanel.Visibility = Visibility.Collapsed;
                return true;

            case UniversalSearchKind.ObsidianNote:
                AppLauncher.OpenObsidianFile(_config, item.Payload);
                AddActivity("OBSIDIAN", $"Ouvert : {item.Title}");
                HideHud();
                return true;

            case UniversalSearchKind.Command:
                ExecuteBuiltInCommand(item.Payload);
                SearchResultsPanel.Visibility = Visibility.Collapsed;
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

        var text = PromptInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(text) && _attachments.Count == 0)
        {
            return;
        }

        SearchResultsPanel.Visibility = Visibility.Collapsed;
        var currentAttachments = _attachments.ToList();
        AddActivity("PROMPT", string.IsNullOrWhiteSpace(text) ? $"({currentAttachments.Count} pièce(s) jointe(s))" : text);
        QuerySubmitted?.Invoke(text, currentAttachments);
    }

    private void ShowAtTopCenter(bool activateFocus)
    {
        if (!IsLoaded)
        {
            Left = -10000;
            Top = -10000;
            Show();
        }

        UpdateLayout();
        Measure(new WpfSize(double.PositiveInfinity, double.PositiveInfinity));

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        SetWindowNoActivate(hwnd, !activateFocus);
        RepositionTopCenter();
        Visibility = Visibility.Visible;

        if (activateFocus)
        {
            ForceForeground(hwnd);
        }
    }

    private void RepositionTopCenter()
    {
        NativeMethods.GetCursorPos(out var pt);
        var hMon = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        double leftDip = 0, topDip = 0, widthDip = SystemParameters.PrimaryScreenWidth;

        var scaleX = 1.0;
        var scaleY = 1.0;
        if (hMon != IntPtr.Zero && NativeMethods.GetDpiForMonitor(hMon, NativeMethods.MDT_EFFECTIVE_DPI, out var dx, out var dy) == 0)
        {
            scaleX = dx / 96.0;
            scaleY = dy / 96.0;
        }

        if (hMon != IntPtr.Zero && NativeMethods.GetMonitorInfo(hMon, ref mi))
        {
            leftDip = mi.rcWork.left / scaleX;
            topDip = mi.rcWork.top / scaleY;
            widthDip = (mi.rcWork.right - mi.rcWork.left) / scaleX;
        }

        UpdateLayout();
        var winWidth = ActualWidth > 10 ? ActualWidth : (HudShell.Visibility == Visibility.Visible ? HudShell.Width + 28 : 500);
        Left = leftDip + Math.Max(0, (widthDip - winWidth) / 2.0);
        Top = topDip + 8;
    }

    private static void SetWindowNoActivate(IntPtr hwnd, bool noActivate)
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

    private static void ForceForeground(IntPtr hwnd)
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
            return Geometry.Empty;
        }

        if (clamped >= 0.999)
        {
            return new EllipseGeometry(new WpfPoint(cx, cy), radius, radius);
        }

        var startDeg = -90.0;
        var sweepDeg = clamped * 360.0;
        var endDeg = startDeg + sweepDeg;

        var sRad = startDeg * Math.PI / 180.0;
        var eRad = endDeg * Math.PI / 180.0;
        var p1 = new WpfPoint(cx + (radius * Math.Cos(sRad)), cy + (radius * Math.Sin(sRad)));
        var p2 = new WpfPoint(cx + (radius * Math.Cos(eRad)), cy + (radius * Math.Sin(eRad)));

        var fig = new PathFigure { StartPoint = p1, IsClosed = false };
        fig.Segments.Add(new ArcSegment(p2, new WpfSize(radius, radius), 0, sweepDeg > 180.0, SweepDirection.Clockwise, true));
        return new PathGeometry([fig]);
    }

    // --- Event Handlers ---

    private void OnHudDeactivated(object? sender, EventArgs e)
    {
        if (_isAmbientToastOnly || _suppressDeactivateHide)
        {
            return;
        }

        // Ignore brief deactivation if Settings or Capture dialog owns focus.
        if (System.Windows.Application.Current?.Windows.OfType<Window>().Any(w => w != this && w.IsVisible && w.IsActive) == true)
        {
            return;
        }

        HideHud();
    }

    private void OnHudDragOver(object sender, WpfDragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(WpfDataFormats.FileDrop) || e.Data.GetDataPresent(WpfDataFormats.UnicodeText)
            ? System.Windows.DragDropEffects.Copy
            : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void OnHudDrop(object sender, WpfDragEventArgs e)
    {
        if (e.Data.GetDataPresent(WpfDataFormats.FileDrop) && e.Data.GetData(WpfDataFormats.FileDrop) is string[] files)
        {
            foreach (var file in files.Take(4))
            {
                AddDroppedFile(file);
            }

            ShowExpanded(activateFocus: true, statusMessage: $"{files.Length} fichier(s) joint(s).");
        }
        else if (e.Data.GetDataPresent(WpfDataFormats.UnicodeText) && e.Data.GetData(WpfDataFormats.UnicodeText) is string txt)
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

    private void PromptInput_TextChanged(object sender, TextChangedEventArgs e) => UpdateSearchSuggestions();

    private void PromptInput_PreviewKeyDown(object sender, WpfKeyEventArgs e)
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
        else if (e.Key == Key.Down && SearchResultsPanel.Visibility == Visibility.Visible && _searchResults.Count > 0)
        {
            SearchResultsList.SelectedIndex = Math.Min(_searchResults.Count - 1, SearchResultsList.SelectedIndex + 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && SearchResultsPanel.Visibility == Visibility.Visible && _searchResults.Count > 0)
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

    private void SearchResultsList_MouseUp(object sender, WpfMouseButtonEventArgs e)
    {
        if (SearchResultsList.SelectedItem is UniversalSearchResult hit)
        {
            TryExecuteSearchSelection(hit);
        }
    }

    private void SearchResultsList_KeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Enter && SearchResultsList.SelectedItem is UniversalSearchResult hit)
        {
            TryExecuteSearchSelection(hit);
            e.Handled = true;
        }
    }

    private void SendBtn_Click(object sender, RoutedEventArgs e) => SubmitPrompt();
    private void CaptureBtn_Click(object sender, RoutedEventArgs e) => CaptureRequested?.Invoke();
    private void MicBtn_MouseDown(object sender, WpfMouseButtonEventArgs e)
    {
        MicBtn.CaptureMouse();
        PushToTalkMousePressed?.Invoke();
    }

    private void MicBtn_MouseUp(object sender, WpfMouseButtonEventArgs e)
    {
        if (MicBtn.IsMouseCaptured)
        {
            MicBtn.ReleaseMouseCapture();
        }
        PushToTalkMouseReleased?.Invoke();
    }
    private void LmStatusBtn_Click(object sender, RoutedEventArgs e) => StartLmStudioRequested?.Invoke();
    private void CmdCenterToggleBtn_Click(object sender, RoutedEventArgs e) => SetCommandCenterOpen(!_isCommandCenterOpen);
    private void SettingsBtn_Click(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke();
    private void CloseBtn_Click(object sender, RoutedEventArgs e) => HideHud();

    private void RemoveAttachmentBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: AttachmentItem item })
        {
            _attachments.Remove(item);
            AttachmentsControl.Visibility = _attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ConfirmActionsBtn_Click(object sender, RoutedEventArgs e)
    {
        var actions = _pendingActions;
        _pendingActions = [];
        ApprovalPanel.Visibility = Visibility.Collapsed;
        if (actions.Count > 0)
        {
            PendingActionsConfirmed?.Invoke(actions);
        }
    }

    private void AntigravityBtn_Click(object sender, RoutedEventArgs e)
    {
        ApprovalPanel.Visibility = Visibility.Collapsed;
        AntigravityRequested?.Invoke(_pendingAntigravityPrompt);
    }

    private void DismissApprovalBtn_Click(object sender, RoutedEventArgs e)
    {
        _pendingActions = [];
        ApprovalPanel.Visibility = Visibility.Collapsed;
        SetVisualState(HudVisualState.Idle, "Prêt.");
    }

    private void ToastAskBtn_Click(object sender, RoutedEventArgs e)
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

    private void ToastNoteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_toastEntry is null) return;
        QuickObsidianNoteRequested?.Invoke(_toastEntry.Text);
        HideHud();
    }

    private void ToastCloseBtn_Click(object sender, RoutedEventArgs e) => HideHud();

    private void Pomo25Btn_Click(object sender, RoutedEventArgs e)
    {
        _timerService?.StartPomodoro(25);
        RefreshPomodoroVisuals();
        AddActivity("POMODORO", "Session 25m démarrée.");
    }

    private void Pomo5Btn_Click(object sender, RoutedEventArgs e)
    {
        _timerService?.StartPomodoro(5, "Pause 5m");
        RefreshPomodoroVisuals();
        AddActivity("POMODORO", "Pause 5m démarrée.");
    }

    private void PomoPauseBtn_Click(object sender, RoutedEventArgs e)
    {
        _timerService?.TogglePausePomodoro();
        RefreshPomodoroVisuals();
    }

    private void PomoStopBtn_Click(object sender, RoutedEventArgs e)
    {
        _timerService?.StopPomodoro();
        RefreshPomodoroVisuals();
    }

    private void SwitchTab(int index)
    {
        TabModesPanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        TabClipPanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        TabObsidianPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        TabLogPanel.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;

        var activeStyle = (Style)FindResource("PrimaryEmeraldButton");
        var normalStyle = (Style)FindResource("HudButton");
        TabModesBtn.Style = index == 0 ? activeStyle : normalStyle;
        TabClipBtn.Style = index == 1 ? activeStyle : normalStyle;
        TabObsidianBtn.Style = index == 2 ? activeStyle : normalStyle;
        TabLogBtn.Style = index == 3 ? activeStyle : normalStyle;
    }

    private void TabModesBtn_Click(object sender, RoutedEventArgs e) => SwitchTab(0);
    private void TabClipBtn_Click(object sender, RoutedEventArgs e) { RefreshClipboardVault(); SwitchTab(1); }
    private void TabObsidianBtn_Click(object sender, RoutedEventArgs e) { RefreshObsidianNotes(); SwitchTab(2); }
    private void TabLogBtn_Click(object sender, RoutedEventArgs e) => SwitchTab(3);

    private void WorkspaceCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: WorkspaceMode ws })
        {
            WorkspaceActivatedRequested?.Invoke(ws);
        }
    }

    private void MediaPrevBtn_Click(object sender, RoutedEventArgs e) => ActionExecutor.ExecuteMediaCommand("previous");
    private void MediaPlayBtn_Click(object sender, RoutedEventArgs e) => ActionExecutor.ExecuteMediaCommand("play_pause");
    private void MediaNextBtn_Click(object sender, RoutedEventArgs e) => ActionExecutor.ExecuteMediaCommand("next");
    private void MediaMuteBtn_Click(object sender, RoutedEventArgs e) => ActionExecutor.ExecuteMediaCommand("mute");

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressVolumeEvent) return;
        var v = (int)Math.Round(e.NewValue);
        VolumeLabel.Text = $"{v}%";
        ActionExecutor.ExecuteMediaCommand("set_volume", v.ToString());
    }

    private void ClearClipboardBtn_Click(object sender, RoutedEventArgs e) => _clipboardService?.ClearUnpinned();

    private void ClipPinBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: ClipboardEntry entry })
        {
            _clipboardService?.TogglePin(entry.Id);
        }
    }

    private void ClipCopyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: ClipboardEntry entry })
        {
            _clipboardService?.SuppressNext(entry.Text);
            WpfClipboard.SetText(entry.Text);
            SetVisualState(HudVisualState.Idle, "Copié depuis le coffre F.R.O.G.");
        }
    }

    private void ClipAskBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: ClipboardEntry entry })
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

    private void ClipNoteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: ClipboardEntry entry })
        {
            QuickObsidianNoteRequested?.Invoke(entry.Text);
        }
    }

    private void ClipDelBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: ClipboardEntry entry })
        {
            _clipboardService?.Delete(entry.Id);
        }
    }

    private void QuickObsidianSendBtn_Click(object sender, RoutedEventArgs e)
    {
        var text = QuickObsidianInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;
        QuickObsidianInput.Clear();
        QuickObsidianNoteRequested?.Invoke(text);
    }

    private void ObsidianNotesList_DoubleClick(object sender, WpfMouseButtonEventArgs e)
    {
        if (ObsidianNotesList.SelectedItem is ObsidianNoteRow row)
        {
            AppLauncher.OpenObsidianFile(_config, row.FullPath);
            AddActivity("OBSIDIAN", $"Ouvert : {row.Name}");
        }
    }
}
