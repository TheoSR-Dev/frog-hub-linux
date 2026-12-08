using System;
using System.Linq;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using FrogHub.Models;

namespace FrogHub.UI;

public partial class SettingsWindow : Window
{
    private readonly FrogConfig _draft;

    public FrogConfig? SavedConfig { get; private set; }

    public SettingsWindow() : this(new FrogConfig()) { }

    public SettingsWindow(FrogConfig currentConfig)
    {
        InitializeComponent();
        Icon = FrogIconFactory.CreateTrayWindowIcon(64);
        var json = JsonSerializer.Serialize(currentConfig);
        _draft = JsonSerializer.Deserialize<FrogConfig>(json) ?? new FrogConfig();
        LoadFields();
    }

    private void LoadFields()
    {
        StartWithWindowsChk.IsChecked = _draft.StartWithWindows;
        AutoClipboardChk.IsChecked = _draft.AutoShowOnClipboard;
        TopEdgeDragChk.IsChecked = _draft.AutoShowOnTopEdgeDrag;
        TextHotkeyBox.Text = _draft.TextHudHotkey;
        SecondaryHotkeyBox.Text = _draft.SecondaryTextHudHotkey;
        PttHotkeyBox.Text = _draft.PushToTalkHotkey;
        CaptureHotkeyBox.Text = _draft.CaptureHotkey;
        RadialHotkeyBox.Text = _draft.RadialHotkey;

        if (OperatingSystem.IsLinux())
        {
            var exe = Environment.ProcessPath ?? "FROG";
            LinuxWaylandHintBorder.IsVisible = true;
            LinuxCliCommandsText.Text =
                $"HUD : \"{exe}\" --toggle-hud\n" +
                $"Command Center : \"{exe}\" --command-center\n" +
                $"Roue Radiale : \"{exe}\" --radial\n" +
                $"Capture Vision : \"{exe}\" --capture\n" +
                $"Dictée vocale : \"{exe}\" --ptt-toggle";
        }

        RadialEnabledChk.IsChecked = _draft.RadialEnabled;
        RadialShellOnlyChk.IsChecked = _draft.RadialRestrictToShellSurfaces;
        RadialModeCombo.SelectedIndex = _draft.RadialTriggerMode == TriggerMode.Hold ? 1 : 0;

        RefreshWheelsList();
        RefreshWorkspacesList();

        LmUrlBox.Text = _draft.LmStudioBaseUrl;
        LmModelBox.Text = _draft.PreferredModel;
        LmTimeoutBox.Text = _draft.LlmTimeoutSeconds.ToString();
        ObsidianVaultBox.Text = _draft.ObsidianVaultPath;
        ObsidianInboxBox.Text = _draft.ObsidianInboxFolder;
        WhisperPathBox.Text = _draft.WhisperModelPath;
        SpeakVoiceChk.IsChecked = _draft.SpeakOnVoiceTrigger;
        SpeakTextChk.IsChecked = _draft.SpeakOnTextTrigger;
    }

    private void RefreshWheelsList(int selectIdx = 0)
    {
        WheelsList.ItemsSource = null;
        WheelsList.ItemsSource = _draft.Wheels.Select(w => w.Name).ToList();
        if (_draft.Wheels.Count > 0)
        {
            WheelsList.SelectedIndex = Math.Clamp(selectIdx, 0, _draft.Wheels.Count - 1);
        }
    }

    private RadialWheel? SelectedWheel =>
        WheelsList.SelectedIndex >= 0 && WheelsList.SelectedIndex < _draft.Wheels.Count
            ? _draft.Wheels[WheelsList.SelectedIndex]
            : null;

    private void RefreshWheelItems(int selectIdx = 0)
    {
        WheelItemsList.ItemsSource = null;
        var wheel = SelectedWheel;
        if (wheel is null)
        {
            return;
        }

        WheelItemsList.ItemsSource = wheel.Items.Select(i => i.Name).ToList();
        if (wheel.Items.Count > 0)
        {
            WheelItemsList.SelectedIndex = Math.Clamp(selectIdx, 0, wheel.Items.Count - 1);
        }
    }

    private void WheelsList_SelectionChanged(object? sender, SelectionChangedEventArgs e) => RefreshWheelItems();

    private void WheelItemsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var wheel = SelectedWheel;
        if (wheel is null || WheelItemsList.SelectedIndex < 0 || WheelItemsList.SelectedIndex >= wheel.Items.Count)
        {
            return;
        }

        var item = wheel.Items[WheelItemsList.SelectedIndex];
        ItemNameBox.Text = item.Name;
        ItemExeBox.Text = item.Executable;
        ItemProcBox.Text = item.ProcessName;
        ItemAccentBox.Text = item.AccentHex;
    }

    private void AddWheelBtn_Click(object? sender, RoutedEventArgs e)
    {
        _draft.Wheels.Add(new RadialWheel { Name = $"Roue {_draft.Wheels.Count + 1}" });
        RefreshWheelsList(_draft.Wheels.Count - 1);
    }

    private void RemoveWheelBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_draft.Wheels.Count <= 1 || SelectedWheel is null)
        {
            return;
        }

        _draft.Wheels.RemoveAt(WheelsList.SelectedIndex);
        RefreshWheelsList();
    }

    private void AddWheelItemBtn_Click(object? sender, RoutedEventArgs e)
    {
        var wheel = SelectedWheel;
        if (wheel is null) return;
        var rawName = ItemNameBox.Text ?? string.Empty;
        var name = string.IsNullOrWhiteSpace(rawName) ? "Nouvelle App" : rawName.Trim();
        var rawAccent = ItemAccentBox.Text ?? string.Empty;
        wheel.Items.Add(new RadialItem
        {
            Name = name,
            Executable = (ItemExeBox.Text ?? string.Empty).Trim(),
            ProcessName = (ItemProcBox.Text ?? string.Empty).Trim(),
            AccentHex = string.IsNullOrWhiteSpace(rawAccent) ? "#10B981" : rawAccent.Trim()
        });
        RefreshWheelItems(wheel.Items.Count - 1);
    }

    private void UpdateWheelItemBtn_Click(object? sender, RoutedEventArgs e)
    {
        var wheel = SelectedWheel;
        if (wheel is null || WheelItemsList.SelectedIndex < 0 || WheelItemsList.SelectedIndex >= wheel.Items.Count) return;
        var item = wheel.Items[WheelItemsList.SelectedIndex];
        var rawAccent = ItemAccentBox.Text ?? string.Empty;
        item.Name = (ItemNameBox.Text ?? string.Empty).Trim();
        item.Executable = (ItemExeBox.Text ?? string.Empty).Trim();
        item.ProcessName = (ItemProcBox.Text ?? string.Empty).Trim();
        item.AccentHex = string.IsNullOrWhiteSpace(rawAccent) ? "#10B981" : rawAccent.Trim();
        RefreshWheelItems(WheelItemsList.SelectedIndex);
    }

    private void DeleteWheelItemBtn_Click(object? sender, RoutedEventArgs e)
    {
        var wheel = SelectedWheel;
        if (wheel is null || WheelItemsList.SelectedIndex < 0 || WheelItemsList.SelectedIndex >= wheel.Items.Count) return;
        wheel.Items.RemoveAt(WheelItemsList.SelectedIndex);
        RefreshWheelItems();
    }

    private void RefreshWorkspacesList(int selectIdx = 0)
    {
        WorkspacesList.ItemsSource = null;
        WorkspacesList.ItemsSource = _draft.Workspaces.Select(w => $"{w.Name} — {w.Subtitle}").ToList();
        if (_draft.Workspaces.Count > 0)
        {
            WorkspacesList.SelectedIndex = Math.Clamp(selectIdx, 0, _draft.Workspaces.Count - 1);
        }
    }

    private WorkspaceMode? SelectedWorkspace =>
        WorkspacesList.SelectedIndex >= 0 && WorkspacesList.SelectedIndex < _draft.Workspaces.Count
            ? _draft.Workspaces[WorkspacesList.SelectedIndex]
            : null;

    private void WorkspacesList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var ws = SelectedWorkspace;
        if (ws is null) return;
        WsNameBox.Text = ws.Name;
        WsSubtitleBox.Text = ws.Subtitle;
        WsAppsBox.Text = string.Join(", ", ws.AppNames);
        WsPomoBox.Text = ws.StartPomodoroMinutes.ToString();
        WsLmChk.IsChecked = ws.StartLmStudio;
    }

    private void AddWorkspaceBtn_Click(object? sender, RoutedEventArgs e)
    {
        _draft.Workspaces.Add(new WorkspaceMode
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = $"MODE {_draft.Workspaces.Count + 1}",
            Subtitle = "Nouveau profil",
            AppNames = ["Obsidian"]
        });
        RefreshWorkspacesList(_draft.Workspaces.Count - 1);
    }

    private void RemoveWorkspaceBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedWorkspace is null) return;
        _draft.Workspaces.RemoveAt(WorkspacesList.SelectedIndex);
        RefreshWorkspacesList();
    }

    private void ApplyWorkspaceBtn_Click(object? sender, RoutedEventArgs e)
    {
        var ws = SelectedWorkspace;
        if (ws is null) return;
        ws.Name = (WsNameBox.Text ?? string.Empty).Trim();
        ws.Subtitle = (WsSubtitleBox.Text ?? string.Empty).Trim();
        ws.AppNames = (WsAppsBox.Text ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        ws.StartPomodoroMinutes = int.TryParse((WsPomoBox.Text ?? string.Empty).Trim(), out var m) ? Math.Clamp(m, 0, 180) : 0;
        ws.StartLmStudio = WsLmChk.IsChecked == true;
        RefreshWorkspacesList(WorkspacesList.SelectedIndex);
    }

    private void SaveBtn_Click(object? sender, RoutedEventArgs e)
    {
        _draft.StartWithWindows = StartWithWindowsChk.IsChecked == true;
        _draft.AutoShowOnClipboard = AutoClipboardChk.IsChecked == true;
        _draft.AutoShowOnTopEdgeDrag = TopEdgeDragChk.IsChecked == true;
        _draft.TextHudHotkey = (TextHotkeyBox.Text ?? string.Empty).Trim();
        _draft.SecondaryTextHudHotkey = (SecondaryHotkeyBox.Text ?? string.Empty).Trim();
        _draft.PushToTalkHotkey = (PttHotkeyBox.Text ?? string.Empty).Trim();
        _draft.CaptureHotkey = (CaptureHotkeyBox.Text ?? string.Empty).Trim();
        _draft.RadialHotkey = (RadialHotkeyBox.Text ?? string.Empty).Trim();

        _draft.RadialEnabled = RadialEnabledChk.IsChecked == true;
        _draft.RadialRestrictToShellSurfaces = RadialShellOnlyChk.IsChecked == true;
        _draft.RadialTriggerMode = RadialModeCombo.SelectedIndex == 1 ? TriggerMode.Hold : TriggerMode.Click;

        _draft.LmStudioBaseUrl = (LmUrlBox.Text ?? string.Empty).Trim();
        _draft.PreferredModel = (LmModelBox.Text ?? string.Empty).Trim();
        if (int.TryParse((LmTimeoutBox.Text ?? string.Empty).Trim(), out var timeout))
        {
            _draft.LlmTimeoutSeconds = Math.Clamp(timeout, 10, 300);
        }

        _draft.ObsidianVaultPath = (ObsidianVaultBox.Text ?? string.Empty).Trim();
        var inbox = (ObsidianInboxBox.Text ?? string.Empty).Trim();
        _draft.ObsidianInboxFolder = string.IsNullOrWhiteSpace(inbox) ? "Inbox" : inbox;
        _draft.WhisperModelPath = (WhisperPathBox.Text ?? string.Empty).Trim();
        _draft.SpeakOnVoiceTrigger = SpeakVoiceChk.IsChecked == true;
        _draft.SpeakOnTextTrigger = SpeakTextChk.IsChecked == true;

        SavedConfig = _draft;
        Close(true);
    }

    private void CancelBtn_Click(object? sender, RoutedEventArgs e) => Close(false);
}
