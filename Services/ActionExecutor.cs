using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FrogHub.Models;
using Microsoft.VisualBasic.FileIO;
using NAudio.CoreAudioApi;

namespace FrogHub.Services;

/// <summary>
/// Executes approved F.R.O.G. actions (apps, workspaces, media, timers, Pomodoro, Obsidian, Antigravity, files, PowerShell).
/// </summary>
public sealed class ActionExecutor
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
                "open_folder_vscode" => ExecuteOpenFolder(config.VsCodeExecutable, action, string.Empty),
                "open_folder_terminal" => ExecuteOpenFolder(config.TerminalExecutable, action, "-d "),
                "escalate_antigravity" => ExecuteEscalateAntigravity(config, action),
                "copy_text" => ExecuteCopyText(action),
                "run_powershell" => await ExecutePowerShellAsync(action).ConfigureAwait(false),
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

    private static ActionExecutionResult ExecuteMediaControl(ProposedAction action)
    {
        var cmd = action.Args.GetValueOrDefault("command", string.Empty).Trim().ToLowerInvariant();
        switch (cmd)
        {
            case "play_pause":
                SendMediaKey(NativeMethods.VK_MEDIA_PLAY_PAUSE);
                return new ActionExecutionResult(true, "Lecture/Pause basculée.");
            case "next":
                SendMediaKey(NativeMethods.VK_MEDIA_NEXT_TRACK);
                return new ActionExecutionResult(true, "Piste suivante.");
            case "previous":
                SendMediaKey(NativeMethods.VK_MEDIA_PREV_TRACK);
                return new ActionExecutionResult(true, "Piste précédente.");
            case "mute":
                return AdjustAudio(endpoint => endpoint.AudioEndpointVolume.Mute = !endpoint.AudioEndpointVolume.Mute, "Sourdine basculée.");
            case "volume_up":
                return AdjustAudio(endpoint =>
                {
                    var cur = endpoint.AudioEndpointVolume.MasterVolumeLevelScalar;
                    endpoint.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(cur + 0.10f, 0f, 1f);
                }, "Volume augmenté (+10%).");
            case "volume_down":
                return AdjustAudio(endpoint =>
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
                return AdjustAudio(
                    endpoint => endpoint.AudioEndpointVolume.MasterVolumeLevelScalar = clamped / 100f,
                    $"Volume réglé à {Math.Round(clamped)}%.");
            default:
                return new ActionExecutionResult(false, $"Commande média inconnue : {cmd}");
        }
    }

    private static void SendMediaKey(byte vk)
    {
        NativeMethods.keybd_event(vk, 0, NativeMethods.KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
        NativeMethods.keybd_event(vk, 0, NativeMethods.KEYEVENTF_EXTENDEDKEY | NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    private static ActionExecutionResult AdjustAudio(Action<MMDevice> mutate, string successMessage)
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

    private static ActionExecutionResult ExecuteOpenFolder(string exeTemplate, ProposedAction action, string argPrefix)
    {
        var path = ConfigService.ResolvePath(action.Args.GetValueOrDefault("path", string.Empty));
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return new ActionExecutionResult(false, $"Dossier introuvable : '{path}'.");
        }

        var exe = ConfigService.ResolvePath(exeTemplate);
        if (string.IsNullOrWhiteSpace(exe))
        {
            return new ActionExecutionResult(false, "Exécutable cible non configuré.");
        }

        Process.Start(new ProcessStartInfo(exe)
        {
            Arguments = $"{argPrefix}\"{path}\"",
            UseShellExecute = true
        });
        return new ActionExecutionResult(true, $"Dossier ouvert : {path}");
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

        var encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
        var psi = new ProcessStartInfo("powershell.exe")
        {
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encodedCommand}",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return new ActionExecutionResult(false, "Échec du démarrage de PowerShell.");
        }

        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        var waitTask = proc.WaitForExitAsync();
        var completed = await Task.WhenAny(waitTask, Task.Delay(TimeSpan.FromSeconds(15))).ConfigureAwait(false);
        if (completed != waitTask)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore kill races.
            }
        }

        var stdout = (await stdoutTask.ConfigureAwait(false)).Trim();
        var stderr = (await stderrTask.ConfigureAwait(false)).Trim();

        if (!proc.HasExited)
        {
            return new ActionExecutionResult(false, "Commande PowerShell interrompue (timeout 15s).");
        }

        var combined = string.IsNullOrWhiteSpace(stderr)
            ? stdout
            : string.IsNullOrWhiteSpace(stdout) ? stderr : $"{stdout}\n[stderr]\n{stderr}";

        if (combined.Length > 1200)
        {
            combined = combined[..1200] + "\n...[tronqué]";
        }

        var ok = proc.ExitCode == 0;
        var message = string.IsNullOrWhiteSpace(combined)
            ? (ok ? "Commande PowerShell exécutée." : $"Échec PowerShell (code {proc.ExitCode}).")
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

    private static ActionExecutionResult ExecuteFileDelete(ProposedAction action)
    {
        var path = ConfigService.ResolvePath(action.Args.GetValueOrDefault("path", string.Empty));
        if (string.IsNullOrWhiteSpace(path))
        {
            return new ActionExecutionResult(false, "Chemin manquant.");
        }

        if (File.Exists(path))
        {
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            return new ActionExecutionResult(true, $"Envoyé à la corbeille : {Path.GetFileName(path)}.");
        }

        if (Directory.Exists(path))
        {
            FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            return new ActionExecutionResult(true, $"Dossier envoyé à la corbeille : {Path.GetFileName(path)}.");
        }

        return new ActionExecutionResult(false, $"Élément introuvable : {path}");
    }

    private static string? CategorizeExtension(string ext) => ext switch
    {
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".svg" or ".bmp" => "Images",
        ".pdf" or ".doc" or ".docx" or ".txt" or ".md" or ".xlsx" or ".csv" or ".pptx" => "Documents",
        ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => "Archives",
        ".cs" or ".py" or ".js" or ".ts" or ".json" or ".xml" or ".ps1" or ".xaml" => "Code",
        ".mp4" or ".mkv" or ".mov" or ".mp3" or ".wav" or ".flac" => "Médias",
        _ => null
    };

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Where(c => !invalid.Contains(c)).ToArray());
    }
}
