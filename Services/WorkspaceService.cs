using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FrogHub.Models;

namespace FrogHub.Services;

/// <summary>
/// Activates multi-app F.R.O.G. Workspaces (e.g., Cours, Dev, 3D/Créa, Gaming),
/// optionally starting Pomodoro focus and LM Studio.
/// </summary>
public sealed class WorkspaceService
{
    private readonly TimerService _timerService;

    public WorkspaceService(TimerService timerService)
    {
        _timerService = timerService;
    }

    public async Task<ActionExecutionResult> ActivateAsync(FrogConfig config, WorkspaceMode workspace)
    {
        var launched = new List<string>();
        var failed = new List<string>();

        foreach (var appName in workspace.AppNames)
        {
            var entry = AppLauncher.FindApp(config, appName);
            if (entry is not null && AppLauncher.LaunchOrFocus(entry))
            {
                launched.Add(entry.Name);
            }
            else
            {
                failed.Add(appName);
            }
        }

        if (workspace.StartLmStudio)
        {
            _ = await AppLauncher.StartLmStudioServerAsync(config).ConfigureAwait(false);
        }

        if (workspace.StartPomodoroMinutes > 0)
        {
            _timerService.StartPomodoro(workspace.StartPomodoroMinutes, $"Mode {workspace.Name}");
        }

        var summary = $"Mode {workspace.Name} activé : {string.Join(", ", launched)}";
        if (workspace.StartPomodoroMinutes > 0)
        {
            summary += $" + Pomodoro {workspace.StartPomodoroMinutes}m";
        }

        if (failed.Count > 0)
        {
            summary += $" (introuvables : {string.Join(", ", failed)})";
        }

        return new ActionExecutionResult(launched.Count > 0 || workspace.StartPomodoroMinutes > 0, summary);
    }

    public static WorkspaceMode? FindWorkspace(FrogConfig config, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        var q = query.Trim();
        foreach (var ws in config.Workspaces)
        {
            if (string.Equals(ws.Id, q, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ws.Name, q, StringComparison.OrdinalIgnoreCase) ||
                ws.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                ws.Id.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                return ws;
            }
        }

        return null;
    }
}
