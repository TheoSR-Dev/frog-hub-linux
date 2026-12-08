using System;
using System.Collections.Generic;

namespace FrogHub.Models;

public enum AttachmentKind
{
    Image,
    File,
    ClipboardText
}

public sealed class AttachmentItem
{
    public AttachmentKind Kind { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string? FilePath { get; init; }
    public string? TextContent { get; init; }
    public byte[]? ImagePngBytes { get; init; }
}

public sealed class ProposedAction
{
    public string Type { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public Dictionary<string, string> Args { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool RequiresConfirmation { get; set; }
}

public sealed class AssistantResponse
{
    public string Reply { get; set; } = string.Empty;
    public bool EscalateToAntigravity { get; set; }
    public string AntigravityPrompt { get; set; } = string.Empty;
    public List<ProposedAction> Actions { get; set; } = [];
    public bool IsLmStudioOffline { get; set; }
}

public sealed record ActionExecutionResult(
    bool Success,
    string Message,
    bool CopiedToClipboard = false);

public sealed record TimerEntry(
    Guid Id,
    string Label,
    DateTimeOffset DueAt,
    int TotalSeconds,
    bool IsPomodoro);

public sealed record SystemTelemetrySnapshot(
    double CpuPercent,
    double RamPercent,
    double RamUsedGb,
    double RamTotalGb,
    bool HasBattery,
    int BatteryPercent,
    bool IsCharging);

public enum UniversalSearchKind
{
    Calculator,
    Workspace,
    App,
    ObsidianNote,
    Command
}

public sealed class UniversalSearchResult
{
    public UniversalSearchKind Kind { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string Badge { get; init; } = string.Empty;
    public string Payload { get; init; } = string.Empty;
    public RadialItem? AppItem { get; init; }
    public WorkspaceMode? Workspace { get; init; }
}

public enum HudVisualState
{
    Idle,
    AmbientToast,
    InputReady,
    Listening,
    Thinking,
    ApprovalRequired,
    Error
}
