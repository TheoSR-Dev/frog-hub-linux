using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using FrogHub.Models;

namespace FrogHub.Services;

/// <summary>
/// Zero-latency deterministic intent matcher for math, workspaces, Pomodoro, apps,
/// media, timers, Obsidian quick notes, and automatic Antigravity escalation for existing Obsidian schemas.
/// </summary>
public static partial class OfflineIntentMatcher
{
    public static AssistantResponse? TryMatch(FrogConfig config, string input, IReadOnlyList<AttachmentItem> attachments)
    {
        if (string.IsNullOrWhiteSpace(input) || attachments.Count > 0)
        {
            return null;
        }

        var text = input.Trim();

        // 1. Instant calculation: "= 2*pi*5" or valid arithmetic formula like "12*8"
        if ((text.StartsWith('=') || (text.Any(char.IsDigit) && text.IndexOfAny(['+', '-', '*', '/', '^', '(', ')']) >= 0)) &&
            MathExpressionEvaluator.TryEvaluate(text, out _, out var calcFormatted))
        {
            return BuildSingleAction(
                $"Résultat : {calcFormatted} (copié dans le presse-papiers).",
                "copy_text",
                $"Copier {calcFormatted}",
                new Dictionary<string, string> { ["text"] = calcFormatted });
        }

        // 2. Obsidian quick note: "note obsidian: ..." or "note: ..."
        var noteMatch = NoteRegex().Match(text);
        if (noteMatch.Success)
        {
            var noteBody = noteMatch.Groups[1].Value.Trim();
            if (!string.IsNullOrWhiteSpace(noteBody))
            {
                return BuildSingleAction(
                    $"Note ajoutée dans Obsidian ({config.ObsidianInboxFolder}).",
                    "obsidian_quick_note",
                    "Ajouter note rapide Obsidian",
                    new Dictionary<string, string> { ["content"] = noteBody });
            }
        }

        // 3. Pomodoro: "pomodoro [25] [label]"
        var pomoMatch = PomodoroRegex().Match(text);
        if (pomoMatch.Success)
        {
            var mins = 25;
            if (pomoMatch.Groups[1].Success && int.TryParse(pomoMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMin) && parsedMin > 0)
            {
                mins = parsedMin;
            }

            var label = pomoMatch.Groups[2].Value.Trim();
            if (string.IsNullOrWhiteSpace(label))
            {
                label = $"Focus {mins}m";
            }

            return BuildSingleAction(
                $"Pomodoro {mins} min lancé ({label}).",
                "start_pomodoro",
                $"Démarrer Pomodoro ({mins}m)",
                new Dictionary<string, string>
                {
                    ["minutes"] = mins.ToString(CultureInfo.InvariantCulture),
                    ["label"] = label
                });
        }

        // 4. Timer: "minuteur 5 min [label]" or "timer 30s"
        var timerMatch = TimerRegex().Match(text);
        if (timerMatch.Success && int.TryParse(timerMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var amount) && amount > 0)
        {
            var unit = timerMatch.Groups[2].Value.ToLowerInvariant();
            var seconds = unit.StartsWith('h') ? amount * 3600
                : unit.StartsWith('m') ? amount * 60
                : amount;
            var label = timerMatch.Groups[3].Value.Trim();
            if (string.IsNullOrWhiteSpace(label))
            {
                label = $"Minuteur {amount} {unit}";
            }

            return BuildSingleAction(
                $"Minuteur lancé : {label}.",
                "set_timer",
                $"Démarrer minuteur ({seconds}s)",
                new Dictionary<string, string>
                {
                    ["seconds"] = seconds.ToString(CultureInfo.InvariantCulture),
                    ["label"] = label
                });
        }

        // 5. Workspace mode: "mode cours", "workspace dev"
        var wsMatch = WorkspaceRegex().Match(text);
        if (wsMatch.Success)
        {
            var target = wsMatch.Groups[1].Value.Trim();
            var ws = WorkspaceService.FindWorkspace(config, target);
            if (ws is not null)
            {
                return BuildSingleAction(
                    $"Activation du mode {ws.Name}…",
                    "launch_workspace",
                    $"Activer mode {ws.Name}",
                    new Dictionary<string, string> { ["workspace"] = ws.Name });
            }
        }

        // 6. Volume exact: "volume 40" / "son à 60%"
        var volumeMatch = VolumeRegex().Match(text);
        if (volumeMatch.Success && int.TryParse(volumeMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var vol))
        {
            var clamped = Math.Clamp(vol, 0, 100);
            return BuildSingleAction(
                $"Volume réglé à {clamped}%.",
                "media_control",
                $"Régler volume à {clamped}%",
                new Dictionary<string, string>
                {
                    ["command"] = "set_volume",
                    ["value"] = clamped.ToString(CultureInfo.InvariantCulture)
                });
        }

        // 7. Media quick commands
        var lower = text.ToLowerInvariant();
        if (lower is "pause" or "play" or "lecture" or "play pause" or "play/pause")
        {
            return BuildSingleAction("Lecture/Pause basculée.", "media_control", "Lecture / Pause", new() { ["command"] = "play_pause" });
        }

        if (lower is "suivant" or "next" or "piste suivante" or "musique suivante")
        {
            return BuildSingleAction("Piste suivante.", "media_control", "Piste suivante", new() { ["command"] = "next" });
        }

        if (lower is "précédent" or "precedent" or "previous" or "piste précédente")
        {
            return BuildSingleAction("Piste précédente.", "media_control", "Piste précédente", new() { ["command"] = "previous" });
        }

        if (lower is "mute" or "coupe le son" or "sourdine")
        {
            return BuildSingleAction("Sourdine basculée.", "media_control", "Mute / Unmute", new() { ["command"] = "mute" });
        }

        // 8. Launch/focus known app: "ouvre discord", "lance vs code"
        var openMatch = OpenAppRegex().Match(text);
        if (openMatch.Success)
        {
            var target = openMatch.Groups[1].Value.Trim();
            var app = AppLauncher.FindApp(config, target);
            if (app is not null)
            {
                return BuildSingleAction(
                    $"J'ouvre {app.Name}.",
                    "launch_app",
                    $"Ouvrir {app.Name}",
                    new Dictionary<string, string> { ["app"] = app.Name });
            }
        }

        // 9. Existing Obsidian notes/schemas editing requests -> escalate directly to Antigravity
        if (ObsidianEscalationRegex().IsMatch(text))
        {
            return new AssistantResponse
            {
                Reply = "F.R.O.G. local ne peut pas lire ni annoter tes fichiers/schémas existants dans Obsidian. Clique sur « Ouvrir dans Antigravity » pour confier la tâche avec accès direct à ton coffre.",
                EscalateToAntigravity = true,
                AntigravityPrompt = LmStudioClient.BuildFallbackAntigravityPrompt(config, text),
                Actions = []
            };
        }

        return null;
    }

    private static AssistantResponse BuildSingleAction(
        string reply,
        string type,
        string summary,
        Dictionary<string, string> args)
    {
        var resp = new AssistantResponse
        {
            Reply = reply,
            Actions =
            [
                new ProposedAction
                {
                    Type = type,
                    Summary = summary,
                    Args = args
                }
            ]
        };
        AutonomyPolicy.ApplyPolicy(resp);
        return resp;
    }

    [GeneratedRegex(@"^(?:note(?:\s+obsidian)?\s*[:\-]\s*)(.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex NoteRegex();

    [GeneratedRegex(@"^(?:pomodoro|pomo)(?:\s+(\d+)\s*(?:m|min|minutes?)?)?(?:\s+(.*))?$", RegexOptions.IgnoreCase)]
    private static partial Regex PomodoroRegex();

    [GeneratedRegex(@"^(?:minuteur|timer)\s+(?:de\s+)?(\d+)\s*(s|sec|secondes?|m|min|minutes?|h|heures?)(?:\s+(.*))?$", RegexOptions.IgnoreCase)]
    private static partial Regex TimerRegex();

    [GeneratedRegex(@"^(?:mode|workspace|profil)\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex WorkspaceRegex();

    [GeneratedRegex(@"^(?:volume|son)(?:\s+(?:à|a))?\s+(\d{1,3})\s*%?$", RegexOptions.IgnoreCase)]
    private static partial Regex VolumeRegex();

    [GeneratedRegex(@"^(?:ouvre|ouvrir|lance|lancer|focus)\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex OpenAppRegex();

    [GeneratedRegex(@"(?=.*\b(?:annot\w*|l[ée]gend\w*|modifi\w*|[ée]dit\w*|corrig\w*|compl[ée]t\w*|analys\w*|r[ée]organis\w*)\b)(?=.*\b(?:obsidian|sch[éea]mas?|diagrammes?|coffres?|vaults?)\b)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ObsidianEscalationRegex();
}
