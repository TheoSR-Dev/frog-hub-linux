using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using FrogHub.Models;

namespace FrogHub.UI;

public partial class SettingsWindow : Window
{
    private readonly FrogConfig _draft;

    public FrogConfig? SavedConfig { get; private set; }

    public SettingsWindow(FrogConfig currentConfig)
    {
        InitializeComponent();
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

    private void WheelsList_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshWheelItems();

    private void WheelItemsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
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

    private void AddWheelBtn_Click(object sender, RoutedEventArgs e)
    {
        _draft.Wheels.Add(new RadialWheel { Name = $"Roue {_draft.Wheels.Count + 1}" });
        RefreshWheelsList(_draft.Wheels.Count - 1);
    }

    private void RemoveWheelBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_draft.Wheels.Count <= 1 || SelectedWheel is null)
        {
            return;
        }

        _draft.Wheels.RemoveAt(WheelsList.SelectedIndex);
        RefreshWheelsList();
    }

    private void AddWheelItemBtn_Click(object sender, RoutedEventArgs e)
    {
        var wheel = SelectedWheel;
        if (wheel is null) return;
        var name = string.IsNullOrWhiteSpace(ItemNameBox.Text) ? "Nouvelle App" : ItemNameBox.Text.Trim();
        wheel.Items.Add(new RadialItem
        {
            Name = name,
            Executable = ItemExeBox.Text.Trim(),
            ProcessName = ItemProcBox.Text.Trim(),
            AccentHex = string.IsNullOrWhiteSpace(ItemAccentBox.Text) ? "#10B981" : ItemAccentBox.Text.Trim()
        });
        RefreshWheelItems(wheel.Items.Count - 1);
    }

    private void UpdateWheelItemBtn_Click(object sender, RoutedEventArgs e)
    {
        var wheel = SelectedWheel;
        if (wheel is null || WheelItemsList.SelectedIndex < 0 || WheelItemsList.SelectedIndex >= wheel.Items.Count) return;
        var item = wheel.Items[WheelItemsList.SelectedIndex];
        item.Name = ItemNameBox.Text.Trim();
        item.Executable = ItemExeBox.Text.Trim();
        item.ProcessName = ItemProcBox.Text.Trim();
        item.AccentHex = string.IsNullOrWhiteSpace(ItemAccentBox.Text) ? "#10B981" : ItemAccentBox.Text.Trim();
        RefreshWheelItems(WheelItemsList.SelectedIndex);
    }

    private void DeleteWheelItemBtn_Click(object sender, RoutedEventArgs e)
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

    private void WorkspacesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var ws = SelectedWorkspace;
        if (ws is null) return;
        WsNameBox.Text = ws.Name;
        WsSubtitleBox.Text = ws.Subtitle;
        WsAppsBox.Text = string.Join(", ", ws.AppNames);
        WsPomoBox.Text = ws.StartPomodoroMinutes.ToString();
        WsLmChk.IsChecked = ws.StartLmStudio;
    }

    private void AddWorkspaceBtn_Click(object sender, RoutedEventArgs e)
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

    private void RemoveWorkspaceBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedWorkspace is null) return;
        _draft.Workspaces.RemoveAt(WorkspacesList.SelectedIndex);
        RefreshWorkspacesList();
    }

    private void ApplyWorkspaceBtn_Click(object sender, RoutedEventArgs e)
    {
        var ws = SelectedWorkspace;
        if (ws is null) return;
        ws.Name = WsNameBox.Text.Trim();
        ws.Subtitle = WsSubtitleBox.Text.Trim();
        ws.AppNames = WsAppsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        ws.StartPomodoroMinutes = int.TryParse(WsPomoBox.Text.Trim(), out var m) ? Math.Clamp(m, 0, 180) : 0;
        ws.StartLmStudio = WsLmChk.IsChecked == true;
        RefreshWorkspacesList(WorkspacesList.SelectedIndex);
    }

    private void SaveBtn_Click(object sender, RoutedEventArgs e)
    {
        _draft.StartWithWindows = StartWithWindowsChk.IsChecked == true;
        _draft.AutoShowOnClipboard = AutoClipboardChk.IsChecked == true;
        _draft.AutoShowOnTopEdgeDrag = TopEdgeDragChk.IsChecked == true;
        _draft.TextHudHotkey = TextHotkeyBox.Text.Trim();
        _draft.SecondaryTextHudHotkey = SecondaryHotkeyBox.Text.Trim();
        _draft.PushToTalkHotkey = PttHotkeyBox.Text.Trim();
        _draft.CaptureHotkey = CaptureHotkeyBox.Text.Trim();

        _draft.RadialEnabled = RadialEnabledChk.IsChecked == true;
        _draft.RadialRestrictToShellSurfaces = RadialShellOnlyChk.IsChecked == true;
        _draft.RadialTriggerMode = RadialModeCombo.SelectedIndex == 1 ? TriggerMode.Hold : TriggerMode.Click;

        _draft.LmStudioBaseUrl = LmUrlBox.Text.Trim();
        _draft.PreferredModel = LmModelBox.Text.Trim();
        if (int.TryParse(LmTimeoutBox.Text.Trim(), out var timeout))
        {
            _draft.LlmTimeoutSeconds = Math.Clamp(timeout, 10, 300);
        }

        _draft.ObsidianVaultPath = ObsidianVaultBox.Text.Trim();
        _draft.ObsidianInboxFolder = string.IsNullOrWhiteSpace(ObsidianInboxBox.Text) ? "Inbox" : ObsidianInboxBox.Text.Trim();
        _draft.WhisperModelPath = WhisperPathBox.Text.Trim();
        _draft.SpeakOnVoiceTrigger = SpeakVoiceChk.IsChecked == true;
        _draft.SpeakOnTextTrigger = SpeakTextChk.IsChecked == true;

        SavedConfig = _draft;
        DialogResult = true;
        Close();
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
