using System;
using System.Collections.Generic;
using FrogHub.Models;

namespace FrogHub.Services;

/// <summary>
/// Balanced autonomy policy: read/launch/workspace/media/timer/Obsidian/Antigravity run automatically;
/// PowerShell and filesystem mutations always require 1-click user approval in the Approval Queue.
/// </summary>
public static class AutonomyPolicy
{
    private static readonly HashSet<string> AutoApprovedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "launch_app",
        "launch_workspace",
        "media_control",
        "set_timer",
        "start_pomodoro",
        "obsidian_quick_note",
        "open_obsidian_note",
        "open_folder_vscode",
        "open_folder_terminal",
        "escalate_antigravity",
        "copy_text"
    };

    private static readonly HashSet<string> ConfirmationRequiredTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "run_powershell",
        "run_shell",
        "file_rename",
        "file_move",
        "file_sort",
        "file_write",
        "file_delete"
    };

    public static bool RequiresConfirmation(string? actionType)
    {
        if (string.IsNullOrWhiteSpace(actionType))
        {
            return true;
        }

        if (ConfirmationRequiredTypes.Contains(actionType.Trim()))
        {
            return true;
        }

        return !AutoApprovedTypes.Contains(actionType.Trim());
    }

    public static void ApplyPolicy(AssistantResponse response)
    {
        foreach (var action in response.Actions)
        {
            action.Type = action.Type?.Trim() ?? string.Empty;
            action.RequiresConfirmation = RequiresConfirmation(action.Type);
        }
    }
}
