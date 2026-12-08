using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace FrogHub.Models;

public enum TriggerMode
{
    Click,
    Hold
}

public sealed class RadialItem
{
    public string Name { get; set; } = string.Empty;
    public string Executable { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string IconPath { get; set; } = string.Empty;
    public string AccentHex { get; set; } = "#10B981";
    public string? FocusFallbackUri { get; set; }
}

public sealed class RadialWheel
{
    public string Name { get; set; } = string.Empty;
    public List<RadialItem> Items { get; set; } = [];
}

public sealed class WorkspaceMode
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string AccentHex { get; set; } = "#10B981";
    public List<string> AppNames { get; set; } = [];
    public int StartPomodoroMinutes { get; set; }
    public bool StartLmStudio { get; set; }
}

public sealed class ClipboardEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = string.Empty;
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool IsPinned { get; set; }

    [JsonIgnore]
    public string PinBadge => IsPinned ? "★ " : string.Empty;

    [JsonIgnore]
    public string Preview
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Text))
            {
                return string.Empty;
            }

            var singleLine = Text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
            return singleLine.Length <= 88 ? singleLine : singleLine[..85] + "...";
        }
    }
}

public sealed record ActivityLogEntry(
    DateTimeOffset Timestamp,
    string Category,
    string Message,
    bool IsWarning = false);

/// <summary>
/// Persisted unified configuration schema for F.R.O.G. (%LOCALAPPDATA%\FrogHub\config.json).
/// </summary>
public sealed class FrogConfig
{
    // Radial Wheel
    public bool RadialEnabled { get; set; } = true;
    public TriggerMode RadialTriggerMode { get; set; } = TriggerMode.Click;
    public int RadialHoldDelayMs { get; set; } = 220;
    public bool RadialRestrictToShellSurfaces { get; set; } = true;
    public List<RadialWheel> Wheels { get; set; } = CreateDefaultWheels();

    // HUD & AI
    public string LmStudioBaseUrl { get; set; } = "http://localhost:1234/v1";
    public string PreferredModel { get; set; } = string.Empty;
    public int LlmTimeoutSeconds { get; set; } = 90;
    public string TextHudHotkey { get; set; } = "Ctrl+Shift+Space";
    public string SecondaryTextHudHotkey { get; set; } = "Alt+J";
    public string PushToTalkHotkey { get; set; } = "Ctrl+Alt+Space";
    public string CaptureHotkey { get; set; } = "Ctrl+Shift+S";
    public bool AutoShowOnClipboard { get; set; } = true;
    public bool AutoShowOnTopEdgeDrag { get; set; } = true;
    public int AmbientToastSeconds { get; set; } = 4;
    public int MaxClipboardHistory { get; set; } = 20;

    // Voice (STT + TTS)
    public string WhisperLanguage { get; set; } = "fr";
    public string WhisperModelPath { get; set; } = @"%LOCALAPPDATA%\FrogHub\models\whisper\ggml-base.bin";
    public bool SpeakOnVoiceTrigger { get; set; } = true;
    public bool SpeakOnTextTrigger { get; set; } = false;
    public string PiperExecutablePath { get; set; } = @"%LOCALAPPDATA%\FrogHub\piper\piper.exe";
    public string PiperModelPath { get; set; } = @"%LOCALAPPDATA%\FrogHub\models\piper\fr_FR-upmc-medium.onnx";

    // Integrations
    public string ObsidianVaultPath { get; set; } = string.Empty;
    public string ObsidianInboxFolder { get; set; } = "Inbox";
    public string AntigravityExecutable { get; set; } = @"%LOCALAPPDATA%\Programs\antigravity\Antigravity.exe";
    public string VsCodeExecutable { get; set; } = @"%LOCALAPPDATA%\Programs\Microsoft VS Code\Code.exe";
    public string TerminalExecutable { get; set; } = @"%LOCALAPPDATA%\Microsoft\WindowsApps\wt.exe";
    public string LmStudioExecutable { get; set; } = @"%LOCALAPPDATA%\Programs\LM Studio\LM Studio.exe";
    public string LmsCliPath { get; set; } = @"%USERPROFILE%\.lmstudio\bin\lms.exe";

    // Workspaces & Startup
    public List<WorkspaceMode> Workspaces { get; set; } = CreateDefaultWorkspaces();
    public bool StartWithWindows { get; set; } = true;

    public IReadOnlyList<RadialItem> GetAllApps()
    {
        var result = new List<RadialItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var wheel in Wheels)
        {
            foreach (var item in wheel.Items)
            {
                if (!string.IsNullOrWhiteSpace(item.Name) && seen.Add(item.Name.Trim()))
                {
                    result.Add(item);
                }
            }
        }

        return result;
    }

    public static List<RadialWheel> CreateDefaultWheels() =>
    [
        new RadialWheel
        {
            Name = "Principal",
            Items =
            [
                new() { Name = "Opera", Executable = @"%LOCALAPPDATA%\Programs\Opera\opera.exe", ProcessName = "opera", AccentHex = "#FF1B2D" },
                new() { Name = "Discord", Executable = @"%LOCALAPPDATA%\Discord\Update.exe", Arguments = "--processStart Discord.exe", ProcessName = "Discord", IconPath = @"%LOCALAPPDATA%\Discord\app.ico", AccentHex = "#5865F2" },
                new() { Name = "VS Code", Executable = @"%LOCALAPPDATA%\Programs\Microsoft VS Code\Code.exe", ProcessName = "Code", AccentHex = "#007ACC" },
                new() { Name = "Antigravity", Executable = @"%LOCALAPPDATA%\Programs\antigravity\Antigravity.exe", ProcessName = "Antigravity", AccentHex = "#10B981" },
                new() { Name = "Steam", Executable = @"C:\Program Files (x86)\Steam\steam.exe", ProcessName = "steam", AccentHex = "#1B9CFC", FocusFallbackUri = "steam://open/main" }
            ]
        },
        new RadialWheel
        {
            Name = "Outils",
            Items =
            [
                new() { Name = "Obsidian", Executable = @"%LOCALAPPDATA%\Programs\Obsidian\Obsidian.exe", ProcessName = "Obsidian", AccentHex = "#A855F7" },
                new() { Name = "Terminal", Executable = @"%LOCALAPPDATA%\Microsoft\WindowsApps\wt.exe", ProcessName = "WindowsTerminal", AccentHex = "#10B981" },
                new() { Name = "Explorateur", Executable = @"C:\Windows\explorer.exe", ProcessName = string.Empty, AccentHex = "#F59E0B" },
                new() { Name = "Blockbench", Executable = @"%LOCALAPPDATA%\Programs\Blockbench\Blockbench.exe", ProcessName = "Blockbench", AccentHex = "#38BDF8" },
                new() { Name = "LM Studio", Executable = @"%LOCALAPPDATA%\Programs\LM Studio\LM Studio.exe", ProcessName = "LM Studio", AccentHex = "#EC4899" }
            ]
        }
    ];

    public static List<WorkspaceMode> CreateDefaultWorkspaces() =>
    [
        new WorkspaceMode
        {
            Id = "cours",
            Name = "COURS",
            Subtitle = "Obsidian + Opera + Pomodoro 25m",
            AccentHex = "#A855F7",
            AppNames = ["Obsidian", "Opera"],
            StartPomodoroMinutes = 25,
            StartLmStudio = false
        },
        new WorkspaceMode
        {
            Id = "dev",
            Name = "DEV",
            Subtitle = "Antigravity + Terminal + LM Studio",
            AccentHex = "#10B981",
            AppNames = ["Antigravity", "Terminal", "LM Studio"],
            StartPomodoroMinutes = 0,
            StartLmStudio = true
        },
        new WorkspaceMode
        {
            Id = "crea",
            Name = "3D / CRÉA",
            Subtitle = "Blockbench + Explorateur + Opera",
            AccentHex = "#38BDF8",
            AppNames = ["Blockbench", "Explorateur", "Opera"],
            StartPomodoroMinutes = 0,
            StartLmStudio = false
        },
        new WorkspaceMode
        {
            Id = "gaming",
            Name = "GAMING",
            Subtitle = "Steam + Discord",
            AccentHex = "#F59E0B",
            AppNames = ["Steam", "Discord"],
            StartPomodoroMinutes = 0,
            StartLmStudio = false
        }
    ];
}
