using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FrogHub.Models;
using NAudio.CoreAudioApi;

namespace FrogHub.Services;

/// <summary>
/// Executes approved F.R.O.G. actions (apps, workspaces, media, timers, Pomodoro, Obsidian, Antigravity, files, shell/PowerShell)
/// across Windows and Linux.
/// </summary>
public sealed partial class ActionExecutor
{
    private readonly TimerService _timerService;
    private readonly WorkspaceService _workspaceService;
    private readonly Action<string> _copyToClipboard;

    public ActionExecutor(
        TimerService timerService,
        WorkspaceService workspaceService,
        Action<string> copyToClipboard)
    {
        _timerService = timerService;
        _workspaceService = workspaceService;
        _copyToClipboard = copyToClipboard;
    }

    public async Task<ActionExecutionResult> ExecuteAsync(FrogConfig config, ProposedAction action)
    {
        try
        {
            return action.Type.ToLowerInvariant() switch
            {
                "launch_app" => ExecuteLaunchApp(config, action),
                "launch_workspace" => await ExecuteLaunchWorkspaceAsync(config, action).ConfigureAwait(false),
                "media_control" => ExecuteMediaControl(action),
                "set_timer" => ExecuteSetTimer(action),
                "start_pomodoro" => ExecuteStartPomodoro(action),
                "obsidian_quick_note" => ExecuteObsidianNote(config, action),
                "open_obsidian_note" => ExecuteOpenObsidianNote(config, action),
                "open_folder_vscode" => ExecuteOpenFolderVsCode(config, action),
                "open_folder_terminal" => ExecuteOpenFolderTerminal(config, action),
                "escalate_antigravity" => ExecuteEscalateAntigravity(config, action),
                "copy_text" => ExecuteCopyText(action),
                "run_powershell" => await ExecutePowerShellAsync(action).ConfigureAwait(false),
                "run_shell" => await ExecuteShellAsync(action).ConfigureAwait(false),
                "file_rename" => ExecuteFileRename(action),
                "file_move" => ExecuteFileMove(action),
                "file_sort" => ExecuteFileSort(action),
                "file_write" => ExecuteFileWrite(action),
                "file_delete" => ExecuteFileDelete(action),
                _ => new ActionExecutionResult(false, $"Action inconnue : {action.Type}")
            };
        }
        catch (Exception ex)
        {
            Logger.Error($"Action '{action.Type}' failed", ex);
            return new ActionExecutionResult(false, $"Erreur ({action.Type}) : {ex.Message}");
        }
    }

    private static ActionExecutionResult ExecuteLaunchApp(FrogConfig config, ProposedAction action)
    {
        if (!action.Args.TryGetValue("app", out var appName) || string.IsNullOrWhiteSpace(appName))
        {
            return new ActionExecutionResult(false, "Nom d'application manquant.");
        }

        var entry = AppLauncher.FindApp(config, appName);
        if (entry is null)
        {
            return new ActionExecutionResult(false, $"Application '{appName}' introuvable dans la configuration.");
        }

        return AppLauncher.LaunchOrFocus(entry)
            ? new ActionExecutionResult(true, $"{entry.Name} ouvert / mis au premier plan.")
            : new ActionExecutionResult(false, $"Impossible de lancer {entry.Name}.");
    }

    private async Task<ActionExecutionResult> ExecuteLaunchWorkspaceAsync(FrogConfig config, ProposedAction action)
    {
        var idOrName = action.Args.GetValueOrDefault("workspace", action.Args.GetValueOrDefault("mode", string.Empty));
        var ws = WorkspaceService.FindWorkspace(config, idOrName);
        if (ws is null)
        {
            return new ActionExecutionResult(false, $"Workspace '{idOrName}' introuvable.");
        }

        return await _workspaceService.ActivateAsync(config, ws).ConfigureAwait(false);
    }

    public static ActionExecutionResult ExecuteMediaCommand(string command, string? value = null)
    {
        var action = new ProposedAction
        {
            Type = "media_control",
            Args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["command"] = command
            }
        };
        if (!string.IsNullOrWhiteSpace(value))
        {
            action.Args["value"] = value;
        }

        return ExecuteMediaControl(action);
    }

    public static int? TryGetMasterVolumePercent()
    {
        if (OperatingSystem.IsWindows())
        {
            return TryGetMasterVolumeWindows();
        }

        if (OperatingSystem.IsLinux())
        {
            return TryGetMasterVolumeLinux();
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static int? TryGetMasterVolumeWindows()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return (int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100f);
        }
        catch
        {
            return null;
        }
    }

    private static int? TryGetMasterVolumeLinux()
    {
        var wpctl = PlatformProcess.FindExecutable("wpctl");
        if (!string.IsNullOrWhiteSpace(wpctl))
        {
            var (code, stdout, _) = PlatformProcess.RunCommand(wpctl, ["get-volume", "@DEFAULT_AUDIO_SINK@"], timeoutMs: 2000);
            if (code == 0)
            {
                var m = WpctlVolumeRegex().Match(stdout);
                if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio))
                {
                    return (int)Math.Clamp(Math.Round(ratio * 100.0), 0, 100);
                }
            }
        }

        var pactl = PlatformProcess.FindExecutable("pactl");
        if (!string.IsNullOrWhiteSpace(pactl))
        {
            var (code, stdout, _) = PlatformProcess.RunCommand(pactl, ["get-sink-volume", "@DEFAULT_SINK@"], timeoutMs: 2000);
            if (code == 0)
            {
                var m = PercentRegex().Match(stdout);
                if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct))
                {
                    return Math.Clamp(pct, 0, 100);
                }
            }
        }

        return null;
    }

    private static ActionExecutionResult ExecuteMediaControl(ProposedAction action)
    {
        if (OperatingSystem.IsWindows())
        {
            return ExecuteMediaControlWindows(action);
        }

        if (OperatingSystem.IsLinux())
        {
            return ExecuteMediaControlLinux(action);
        }

        return new ActionExecutionResult(false, "Contrôle média non supporté sur cet OS.");
    }

    [SupportedOSPlatform("windows")]
    private static ActionExecutionResult ExecuteMediaControlWindows(ProposedAction action)
    {
        var cmd = action.Args.GetValueOrDefault("command", string.Empty).Trim().ToLowerInvariant();
        switch (cmd)
        {
            case "play_pause":
                SendMediaKeyWindows(NativeMethods.VK_MEDIA_PLAY_PAUSE);
                return new ActionExecutionResult(true, "Lecture/Pause basculée.");
            case "next":
                SendMediaKeyWindows(NativeMethods.VK_MEDIA_NEXT_TRACK);
                return new ActionExecutionResult(true, "Piste suivante.");
            case "previous":
                SendMediaKeyWindows(NativeMethods.VK_MEDIA_PREV_TRACK);
                return new ActionExecutionResult(true, "Piste précédente.");
            case "mute":
                return AdjustAudioWindows(endpoint => endpoint.AudioEndpointVolume.Mute = !endpoint.AudioEndpointVolume.Mute, "Sourdine basculée.");
            case "volume_up":
                return AdjustAudioWindows(endpoint =>
                {
                    var cur = endpoint.AudioEndpointVolume.MasterVolumeLevelScalar;
                    endpoint.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(cur + 0.10f, 0f, 1f);
                }, "Volume augmenté (+10%).");
            case "volume_down":
                return AdjustAudioWindows(endpoint =>
                {
                    var cur = endpoint.AudioEndpointVolume.MasterVolumeLevelScalar;
                    endpoint.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(cur - 0.10f, 0f, 1f);
                }, "Volume diminué (-10%).");
            case "set_volume":
                if (!action.Args.TryGetValue("value", out var rawVal) ||
                    !float.TryParse(rawVal, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                {
                    return new ActionExecutionResult(false, "Valeur de volume invalide.");
                }

                var clamped = Math.Clamp(pct, 0f, 100f);
                return AdjustAudioWindows(
                    endpoint => endpoint.AudioEndpointVolume.MasterVolumeLevelScalar = clamped / 100f,
                    $"Volume réglé à {Math.Round(clamped)}%.");
            default:
                return new ActionExecutionResult(false, $"Commande média inconnue : {cmd}");
        }
    }

    private static ActionExecutionResult ExecuteMediaControlLinux(ProposedAction action)
    {
        var cmd = action.Args.GetValueOrDefault("command", string.Empty).Trim().ToLowerInvariant();
        switch (cmd)
        {
            case "play_pause":
            case "next":
            case "previous":
            {
                var playerctl = PlatformProcess.FindExecutable("playerctl");
                if (string.IsNullOrWhiteSpace(playerctl))
                {
                    return new ActionExecutionResult(false, "`playerctl` introuvable pour le contrôle média.");
                }

                var arg = cmd switch
                {
                    "play_pause" => "play-pause",
                    "next" => "next",
                    _ => "previous"
                };
                var (code, _, err) = PlatformProcess.RunCommand(playerctl, [arg], timeoutMs: 2500);
                var label = cmd switch
                {
                    "play_pause" => "Lecture/Pause basculée.",
                    "next" => "Piste suivante.",
                    _ => "Piste précédente."
                };
                return code == 0
                    ? new ActionExecutionResult(true, label)
                    : new ActionExecutionResult(false, string.IsNullOrWhiteSpace(err) ? "Aucun lecteur média actif." : err.Trim());
            }

            case "mute":
                return RunLinuxVolumeCommand(
                    wpctlArgs: ["set-mute", "@DEFAULT_AUDIO_SINK@", "toggle"],
                    pactlArgs: ["set-sink-mute", "@DEFAULT_SINK@", "toggle"],
                    successMessage: "Sourdine basculée.");

            case "volume_up":
                return RunLinuxVolumeCommand(
                    wpctlArgs: ["set-volume", "-l", "1.0", "@DEFAULT_AUDIO_SINK@", "10%+"],
                    pactlArgs: ["set-sink-volume", "@DEFAULT_SINK@", "+10%"],
                    successMessage: "Volume augmenté (+10%).");

            case "volume_down":
                return RunLinuxVolumeCommand(
                    wpctlArgs: ["set-volume", "@DEFAULT_AUDIO_SINK@", "10%-"],
                    pactlArgs: ["set-sink-volume", "@DEFAULT_SINK@", "-10%"],
                    successMessage: "Volume diminué (-10%).");

            case "set_volume":
            {
                if (!action.Args.TryGetValue("value", out var rawVal) ||
                    !float.TryParse(rawVal, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                {
                    return new ActionExecutionResult(false, "Valeur de volume invalide.");
                }

                var clamped = (int)Math.Round(Math.Clamp(pct, 0f, 100f));
                var ratio = (clamped / 100.0).ToString("0.00", CultureInfo.InvariantCulture);
                return RunLinuxVolumeCommand(
                    wpctlArgs: ["set-volume", "@DEFAULT_AUDIO_SINK@", ratio],
                    pactlArgs: ["set-sink-volume", "@DEFAULT_SINK@", $"{clamped}%"],
                    successMessage: $"Volume réglé à {clamped}%.");
            }

            default:
                return new ActionExecutionResult(false, $"Commande média inconnue : {cmd}");
        }
    }

    private static ActionExecutionResult RunLinuxVolumeCommand(string[] wpctlArgs, string[] pactlArgs, string successMessage)
    {
        var wpctl = PlatformProcess.FindExecutable("wpctl");
        if (!string.IsNullOrWhiteSpace(wpctl))
        {
            var (code, _, _) = PlatformProcess.RunCommand(wpctl, wpctlArgs, timeoutMs: 2500);
            if (code == 0)
            {
                return new ActionExecutionResult(true, successMessage);
            }
        }

        var pactl = PlatformProcess.FindExecutable("pactl");
        if (!string.IsNullOrWhiteSpace(pactl))
        {
            var (code, _, _) = PlatformProcess.RunCommand(pactl, pactlArgs, timeoutMs: 2500);
            if (code == 0)
            {
                return new ActionExecutionResult(true, successMessage);
            }
        }

        return new ActionExecutionResult(false, "Aucun backend audio détecté (wpctl/pactl).");
    }

    [SupportedOSPlatform("windows")]
    private static void SendMediaKeyWindows(byte vk)
    {
        NativeMethods.keybd_event(vk, 0, NativeMethods.KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
        NativeMethods.keybd_event(vk, 0, NativeMethods.KEYEVENTF_EXTENDEDKEY | NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    [SupportedOSPlatform("windows")]
    private static ActionExecutionResult AdjustAudioWindows(Action<MMDevice> mutate, string successMessage)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        mutate(device);
        return new ActionExecutionResult(true, successMessage);
    }

    private ActionExecutionResult ExecuteSetTimer(ProposedAction action)
    {
        if (!action.Args.TryGetValue("seconds", out var secStr) ||
            !int.TryParse(secStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) ||
            seconds <= 0)
        {
            return new ActionExecutionResult(false, "Durée de minuteur invalide.");
        }

        var label = action.Args.GetValueOrDefault("label", "Minuteur");
        var entry = _timerService.Schedule(seconds, label);
        return new ActionExecutionResult(true, $"Minuteur '{entry.Label}' programmé pour {entry.DueAt:HH:mm:ss}.");
    }

    private ActionExecutionResult ExecuteStartPomodoro(ProposedAction action)
    {
        var minutes = 25;
        if (action.Args.TryGetValue("minutes", out var minStr) &&
            int.TryParse(minStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
            parsed > 0)
        {
            minutes = parsed;
        }

        var label = action.Args.GetValueOrDefault("label", $"Focus {minutes}m");
        var entry = _timerService.StartPomodoro(minutes, label);
        return new ActionExecutionResult(true, $"Pomodoro '{entry.Label}' démarré jusqu'à {entry.DueAt:HH:mm:ss}.");
    }

    private static ActionExecutionResult ExecuteObsidianNote(FrogConfig config, ProposedAction action)
    {
        var vault = ConfigService.ResolveObsidianVaultPath(config);
        if (string.IsNullOrWhiteSpace(vault))
        {
            return new ActionExecutionResult(false, "Aucun coffre Obsidian détecté (configure ObsidianVaultPath dans Réglages).");
        }

        var content = action.Args.GetValueOrDefault("content", string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(content))
        {
            return new ActionExecutionResult(false, "Contenu de note vide.");
        }

        var title = action.Args.GetValueOrDefault("title", string.Empty).Trim();
        var writtenPath = WriteObsidianNote(vault, config.ObsidianInboxFolder, title, content);
        return new ActionExecutionResult(true, $"Note enregistrée dans {Path.GetFileName(writtenPath)}.");
    }

    private static ActionExecutionResult ExecuteOpenObsidianNote(FrogConfig config, ProposedAction action)
    {
        var path = ConfigService.ResolvePath(action.Args.GetValueOrDefault("path", string.Empty));
        return AppLauncher.OpenObsidianFile(config, path)
            ? new ActionExecutionResult(true, $"Note ouverte : {Path.GetFileName(path)}")
            : new ActionExecutionResult(false, "Impossible d'ouvrir la note Obsidian.");
    }

    internal static string WriteObsidianNote(string vaultPath, string inboxFolder, string? title, string content)
    {
        var folderName = string.IsNullOrWhiteSpace(inboxFolder) ? "Inbox" : inboxFolder.Trim();
        var targetDir = Path.Combine(vaultPath, folderName);
        Directory.CreateDirectory(targetDir);

        var fileName = "FROG.md";
        if (!string.IsNullOrWhiteSpace(title))
        {
            var sanitized = SanitizeFileName(title.Trim());
            if (!string.IsNullOrWhiteSpace(sanitized))
            {
                fileName = sanitized.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                    ? sanitized
                    : $"{sanitized}.md";
            }
        }

        var targetPath = Path.Combine(targetDir, fileName);
        var entry = fileName.Equals("FROG.md", StringComparison.OrdinalIgnoreCase)
            ? $"## {DateTime.Now:yyyy-MM-dd HH:mm}\n{content.Trim()}\n\n"
            : $"# {title?.Trim()}\n\n*Créé par F.R.O.G. le {DateTime.Now:yyyy-MM-dd HH:mm}*\n\n{content.Trim()}\n\n";

        File.AppendAllText(targetPath, entry, Encoding.UTF8);
        return targetPath;
    }

    private static ActionExecutionResult ExecuteOpenFolderVsCode(FrogConfig config, ProposedAction action)
    {
        var path = ConfigService.ResolvePath(action.Args.GetValueOrDefault("path", string.Empty));
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return new ActionExecutionResult(false, $"Dossier introuvable : '{path}'.");
        }

        var exe = PlatformProcess.FindExecutable(config.VsCodeExecutable, "code", "codium");
        if (string.IsNullOrWhiteSpace(exe))
        {
            return new ActionExecutionResult(false, "Exécutable VS Code non configuré ou introuvable.");
        }

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = OperatingSystem.IsWindows(),
            WorkingDirectory = path
        };
        if (OperatingSystem.IsWindows())
        {
            psi.Arguments = $"\"{path}\"";
        }
        else
        {
            psi.ArgumentList.Add(path);
        }

        Process.Start(psi);
        return new ActionExecutionResult(true, $"Dossier ouvert : {path}");
    }

    private static ActionExecutionResult ExecuteOpenFolderTerminal(FrogConfig config, ProposedAction action)
    {
        var path = ConfigService.ResolvePath(action.Args.GetValueOrDefault("path", string.Empty));
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return new ActionExecutionResult(false, $"Dossier introuvable : '{path}'.");
        }

        if (OperatingSystem.IsWindows())
        {
            var exe = ConfigService.ResolvePath(config.TerminalExecutable);
            if (string.IsNullOrWhiteSpace(exe))
            {
                return new ActionExecutionResult(false, "Terminal non configuré.");
            }

            Process.Start(new ProcessStartInfo(exe)
            {
                Arguments = $"-d \"{path}\"",
                UseShellExecute = true
            });
            return new ActionExecutionResult(true, $"Terminal ouvert : {path}");
        }

        var term = PlatformProcess.FindExecutable(
            config.TerminalExecutable,
            "konsole", "kitty", "alacritty", "ghostty", "wezterm", "gnome-terminal", "xfce4-terminal", "foot", "xterm");
        if (string.IsNullOrWhiteSpace(term))
        {
            return new ActionExecutionResult(false, "Aucun émulateur de terminal trouvé.");
        }

        var termName = Path.GetFileName(term).ToLowerInvariant();
        var psi = new ProcessStartInfo(term)
        {
            UseShellExecute = false,
            WorkingDirectory = path
        };
        switch (termName)
        {
            case "konsole":
                psi.ArgumentList.Add("--workdir");
                psi.ArgumentList.Add(path);
                break;
            case "kitty":
                psi.ArgumentList.Add("--directory");
                psi.ArgumentList.Add(path);
                break;
            case "alacritty":
            case "foot":
                psi.ArgumentList.Add("--working-directory");
                psi.ArgumentList.Add(path);
                break;
            case "gnome-terminal":
            case "xfce4-terminal":
                psi.ArgumentList.Add($"--working-directory={path}");
                break;
        }

        Process.Start(psi);
        return new ActionExecutionResult(true, $"Terminal ouvert : {path}");
    }

    public ActionExecutionResult EscalateToAntigravity(FrogConfig config, string prompt)
    {
        if (!string.IsNullOrWhiteSpace(prompt))
        {
            _copyToClipboard(prompt);
        }

        var launched = AppLauncher.LaunchOrFocusAntigravity(config);
        return launched
            ? new ActionExecutionResult(true, "Prompt copié dans le presse-papiers et Antigravity ouvert.", CopiedToClipboard: true)
            : new ActionExecutionResult(false, "Prompt copié, mais impossible de lancer Antigravity.", CopiedToClipboard: true);
    }

    private ActionExecutionResult ExecuteEscalateAntigravity(FrogConfig config, ProposedAction action)
    {
        var prompt = action.Args.GetValueOrDefault("prompt", string.Empty);
        return EscalateToAntigravity(config, prompt);
    }

    private ActionExecutionResult ExecuteCopyText(ProposedAction action)
    {
        var text = action.Args.GetValueOrDefault("text", string.Empty);
        if (string.IsNullOrWhiteSpace(text))
        {
            return new ActionExecutionResult(false, "Texte vide.");
        }

        _copyToClipboard(text);
        return new ActionExecutionResult(true, "Copié dans le presse-papiers.", CopiedToClipboard: true);
    }

    internal static async Task<ActionExecutionResult> ExecutePowerShellAsync(ProposedAction action)
    {
        var command = action.Args.GetValueOrDefault("command", string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(command))
        {
            return new ActionExecutionResult(false, "Commande PowerShell vide.");
        }

        if (OperatingSystem.IsWindows())
        {
            var encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
            return await RunShellProcessAsync(
                "powershell.exe",
                ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encodedCommand],
                "PowerShell").ConfigureAwait(false);
        }

        // On Linux/macOS: prefer pwsh if installed, otherwise fall back to bash.
        var pwsh = PlatformProcess.FindExecutable("pwsh");
        if (!string.IsNullOrWhiteSpace(pwsh))
        {
            var encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
            return await RunShellProcessAsync(
                pwsh,
                ["-NoProfile", "-NonInteractive", "-EncodedCommand", encodedCommand],
                "PowerShell").ConfigureAwait(false);
        }

        return await ExecuteShellAsync(action).ConfigureAwait(false);
    }

    internal static async Task<ActionExecutionResult> ExecuteShellAsync(ProposedAction action)
    {
        var command = action.Args.GetValueOrDefault("command", string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(command))
        {
            return new ActionExecutionResult(false, "Commande shell vide.");
        }

        if (OperatingSystem.IsWindows())
        {
            return await ExecutePowerShellAsync(action).ConfigureAwait(false);
        }

        var shell = File.Exists("/bin/bash") ? "/bin/bash" : "/bin/sh";
        return await RunShellProcessAsync(shell, ["-c", command], "Shell").ConfigureAwait(false);
    }

    private static async Task<ActionExecutionResult> RunShellProcessAsync(string executable, string[] args, string label)
    {
        var (exitCode, stdoutRaw, stderrRaw) = await PlatformProcess.RunCommandAsync(executable, args, timeoutMs: 15000).ConfigureAwait(false);
        if (exitCode == -1 && stderrRaw == "Timeout")
        {
            return new ActionExecutionResult(false, $"Commande {label} interrompue (timeout 15s).");
        }

        var stdout = stdoutRaw.Trim();
        var stderr = stderrRaw.Trim();

        var combined = string.IsNullOrWhiteSpace(stderr)
            ? stdout
            : string.IsNullOrWhiteSpace(stdout) ? stderr : $"{stdout}\n[stderr]\n{stderr}";

        if (combined.Length > 1200)
        {
            combined = combined[..1200] + "\n...[tronqué]";
        }

        var ok = exitCode == 0;
        var message = string.IsNullOrWhiteSpace(combined)
            ? (ok ? $"Commande {label} exécutée." : $"Échec {label} (code {exitCode}).")
            : combined;
        return new ActionExecutionResult(ok, message);
    }

    internal static ActionExecutionResult ExecuteFileRename(ProposedAction action)
    {
        var path = ConfigService.ResolvePath(action.Args.GetValueOrDefault("path", string.Empty));
        var newName = SanitizeFileName(action.Args.GetValueOrDefault("new_name", string.Empty));
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(newName))
        {
            return new ActionExecutionResult(false, "Chemin ou nouveau nom invalide.");
        }

        var parent = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(parent))
        {
            return new ActionExecutionResult(false, "Dossier parent introuvable.");
        }

        var dest = Path.Combine(parent, newName);
        if (File.Exists(path))
        {
            File.Move(path, dest, overwrite: false);
            return new ActionExecutionResult(true, $"Fichier renommé en {newName}.");
        }

        if (Directory.Exists(path))
        {
            Directory.Move(path, dest);
            return new ActionExecutionResult(true, $"Dossier renommé en {newName}.");
        }

        return new ActionExecutionResult(false, $"Élément introuvable : {path}");
    }

    internal static ActionExecutionResult ExecuteFileMove(ProposedAction action)
    {
        var source = ConfigService.ResolvePath(action.Args.GetValueOrDefault("source", string.Empty));
        var destDir = ConfigService.ResolvePath(action.Args.GetValueOrDefault("destination_dir", string.Empty));
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(destDir))
        {
            return new ActionExecutionResult(false, "Source ou destination manquante.");
        }

        Directory.CreateDirectory(destDir);
        var name = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var dest = Path.Combine(destDir, name);

        if (File.Exists(source))
        {
            File.Move(source, dest, overwrite: false);
            return new ActionExecutionResult(true, $"Déplacé vers {dest}.");
        }

        if (Directory.Exists(source))
        {
            Directory.Move(source, dest);
            return new ActionExecutionResult(true, $"Dossier déplacé vers {dest}.");
        }

        return new ActionExecutionResult(false, $"Source introuvable : {source}");
    }

    internal static ActionExecutionResult ExecuteFileSort(ProposedAction action)
    {
        var dir = ConfigService.ResolvePath(action.Args.GetValueOrDefault("directory", string.Empty));
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            return new ActionExecutionResult(false, $"Dossier introuvable : {dir}");
        }

        var movedCount = 0;
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            var category = CategorizeExtension(ext);
            if (category is null)
            {
                continue;
            }

            var targetFolder = Path.Combine(dir, category);
            Directory.CreateDirectory(targetFolder);
            var targetPath = Path.Combine(targetFolder, Path.GetFileName(file));
            if (!File.Exists(targetPath))
            {
                File.Move(file, targetPath);
                movedCount++;
            }
        }

        return new ActionExecutionResult(true, $"{movedCount} fichier(s) trié(s) dans {dir}.");
    }

    internal static ActionExecutionResult ExecuteFileWrite(ProposedAction action)
    {
        var path = ConfigService.ResolvePath(action.Args.GetValueOrDefault("path", string.Empty));
        var content = action.Args.GetValueOrDefault("content", string.Empty);
        if (string.IsNullOrWhiteSpace(path))
        {
            return new ActionExecutionResult(false, "Chemin de fichier manquant.");
        }

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(path, content, Encoding.UTF8);
        return new ActionExecutionResult(true, $"Fichier écrit : {Path.GetFileName(path)}.");
    }

    internal static ActionExecutionResult ExecuteFileDelete(ProposedAction action)
    {
        var path = ConfigService.ResolvePath(action.Args.GetValueOrDefault("path", string.Empty));
        if (string.IsNullOrWhiteSpace(path))
        {
            return new ActionExecutionResult(false, "Chemin manquant.");
        }

        var isFile = File.Exists(path);
        var isDir = Directory.Exists(path);
        if (!isFile && !isDir)
        {
            return new ActionExecutionResult(false, $"Élément introuvable : {path}");
        }

        var ok = OperatingSystem.IsWindows()
            ? MoveToRecycleBinWindows(path)
            : MoveToTrashLinux(path, isDir);

        if (!ok)
        {
            return new ActionExecutionResult(false, $"Impossible d'envoyer à la corbeille : {Path.GetFileName(path)}.");
        }

        return isDir
            ? new ActionExecutionResult(true, $"Dossier envoyé à la corbeille : {Path.GetFileName(path)}.")
            : new ActionExecutionResult(true, $"Envoyé à la corbeille : {Path.GetFileName(path)}.");
    }

    private static bool MoveToRecycleBinWindows(string path)
    {
        var op = new NativeMethods.SHFILEOPSTRUCT
        {
            wFunc = NativeMethods.FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = NativeMethods.FOF_ALLOWUNDO | NativeMethods.FOF_NOCONFIRMATION | NativeMethods.FOF_SILENT
        };
        return NativeMethods.SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
    }

    private static bool MoveToTrashLinux(string path, bool isDir)
    {
        var gio = PlatformProcess.FindExecutable("gio");
        if (!string.IsNullOrWhiteSpace(gio))
        {
            var (code, _, _) = PlatformProcess.RunCommand(gio, ["trash", path], timeoutMs: 5000);
            if (code == 0)
            {
                return true;
            }
        }

        var kioclient = PlatformProcess.FindExecutable("kioclient", "kioclient5");
        if (!string.IsNullOrWhiteSpace(kioclient))
        {
            var (code, _, _) = PlatformProcess.RunCommand(kioclient, ["move", path, "trash:/"], timeoutMs: 5000);
            if (code == 0)
            {
                return true;
            }
        }

        // Manual FreeDesktop.org Trash specification fallback (~/.local/share/Trash)
        try
        {
            var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            var trashFiles = Path.Combine(dataHome, "Trash", "files");
            var trashInfo = Path.Combine(dataHome, "Trash", "info");
            Directory.CreateDirectory(trashFiles);
            Directory.CreateDirectory(trashInfo);

            var baseName = Path.GetFileName(path.TrimEnd('/'));
            var uniqueName = baseName;
            var counter = 1;
            while (File.Exists(Path.Combine(trashFiles, uniqueName)) || Directory.Exists(Path.Combine(trashFiles, uniqueName)))
            {
                uniqueName = $"{baseName}.{counter++}";
            }

            var infoContent = $"[Trash Info]\nPath={Uri.EscapeDataString(path).Replace("%2F", "/")}\nDeletionDate={DateTime.Now:yyyy-MM-ddTHH:mm:ss}\n";
            File.WriteAllText(Path.Combine(trashInfo, uniqueName + ".trashinfo"), infoContent, Encoding.UTF8);

            var target = Path.Combine(trashFiles, uniqueName);
            if (isDir)
            {
                Directory.Move(path, target);
            }
            else
            {
                File.Move(path, target);
            }

            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"Manual trash fallback failed for '{path}'", ex);
            return false;
        }
    }

    private static string? CategorizeExtension(string ext) => ext switch
    {
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".svg" or ".bmp" => "Images",
        ".pdf" or ".doc" or ".docx" or ".txt" or ".md" or ".xlsx" or ".csv" or ".pptx" => "Documents",
        ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => "Archives",
        ".cs" or ".py" or ".js" or ".ts" or ".json" or ".xml" or ".ps1" or ".sh" or ".xaml" or ".axaml" => "Code",
        ".mp4" or ".mkv" or ".mov" or ".mp3" or ".wav" or ".flac" => "Médias",
        _ => null
    };

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Where(c => !invalid.Contains(c)).ToArray());
    }

    [GeneratedRegex(@"Volume:\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex WpctlVolumeRegex();

    [GeneratedRegex(@"(\d{1,3})%")]
    private static partial Regex PercentRegex();
}
