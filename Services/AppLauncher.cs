using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FrogHub.Models;

namespace FrogHub.Services;

/// <summary>
/// Launches or focuses Windows applications, Antigravity, Obsidian files, and LM Studio.
/// </summary>
public static class AppLauncher
{
    public static RadialItem? FindApp(FrogConfig config, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        var trimmed = query.Trim();
        var apps = config.GetAllApps();
        return apps.FirstOrDefault(a => string.Equals(a.Name, trimmed, StringComparison.OrdinalIgnoreCase))
            ?? apps.FirstOrDefault(a => a.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains(a.Name, StringComparison.OrdinalIgnoreCase));
    }

    public static bool LaunchOrFocus(RadialItem item)
    {
        try
        {
            var pids = new HashSet<uint>();
            if (!string.IsNullOrWhiteSpace(item.ProcessName))
            {
                foreach (var proc in Process.GetProcessesByName(item.ProcessName))
                {
                    try
                    {
                        pids.Add((uint)proc.Id);
                    }
                    finally
                    {
                        proc.Dispose();
                    }
                }
            }

            if (pids.Count > 0)
            {
                var hwnd = FindMainWindowForProcesses(pids, item);
                if (hwnd != IntPtr.Zero)
                {
                    FocusWindow(hwnd);
                    return true;
                }

                if (!string.IsNullOrWhiteSpace(item.FocusFallbackUri))
                {
                    Process.Start(new ProcessStartInfo(item.FocusFallbackUri) { UseShellExecute = true });
                    return true;
                }
            }

            var exe = ConfigService.ResolvePath(item.Executable);
            if (string.IsNullOrWhiteSpace(exe))
            {
                Logger.Error($"Executable not configured for '{item.Name}'");
                return false;
            }

            if (ShouldRequireFileExists(exe) && !File.Exists(exe))
            {
                Logger.Error($"Executable not found for '{item.Name}': '{exe}'");
                return false;
            }

            var workingDir = ShouldRequireFileExists(exe) ? Path.GetDirectoryName(exe) ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(workingDir) ||
                workingDir.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
            {
                workingDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }

            Process.Start(new ProcessStartInfo(exe)
            {
                Arguments = item.Arguments ?? string.Empty,
                UseShellExecute = true,
                WorkingDirectory = workingDir
            });
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to launch or focus '{item.Name}'", ex);
            return false;
        }
    }

    public static bool LaunchOrFocusAntigravity(FrogConfig config)
    {
        var configured = FindApp(config, "Antigravity");
        var entry = configured ?? new RadialItem
        {
            Name = "Antigravity",
            Executable = config.AntigravityExecutable,
            ProcessName = "Antigravity"
        };
        return LaunchOrFocus(entry);
    }

    public static bool OpenObsidianFile(FrogConfig config, string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
        {
            return false;
        }

        try
        {
            var vault = ConfigService.ResolveObsidianVaultPath(config);
            if (!string.IsNullOrWhiteSpace(vault))
            {
                var rel = Path.GetRelativePath(vault, fullPath).Replace('\\', '/');
                if (!rel.StartsWith("..", StringComparison.Ordinal))
                {
                    var vaultName = Path.GetFileName(vault.TrimEnd('\\', '/'));
                    var uri = $"obsidian://open?vault={Uri.EscapeDataString(vaultName)}&file={Uri.EscapeDataString(rel)}";
                    Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                    return true;
                }
            }

            Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"OpenObsidianFile failed for '{fullPath}'", ex);
            return false;
        }
    }

    public static async Task<(bool Started, string Message)> StartLmStudioServerAsync(FrogConfig config)
    {
        var cliPath = ConfigService.ResolvePath(config.LmsCliPath);
        if (!string.IsNullOrWhiteSpace(cliPath) && File.Exists(cliPath))
        {
            try
            {
                var psi = new ProcessStartInfo(cliPath, "server start")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    await proc.WaitForExitAsync().ConfigureAwait(false);
                    if (proc.ExitCode == 0)
                    {
                        return (true, "Serveur LM Studio démarré via `lms`.");
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error("lms server start failed; falling back to LM Studio GUI", ex);
            }
        }

        var guiEntry = FindApp(config, "LM Studio") ?? new RadialItem
        {
            Name = "LM Studio",
            Executable = config.LmStudioExecutable,
            ProcessName = "LM Studio"
        };
        var ok = LaunchOrFocus(guiEntry);
        return ok
            ? (true, "LM Studio ouvert. Active Status: Running (:1234).")
            : (false, "Impossible de lancer LM Studio (vérifie le chemin dans Réglages).");
    }

    internal static bool ShouldRequireFileExists(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return true;
        }

        if (target.Contains("://", StringComparison.Ordinal))
        {
            return false;
        }

        return Path.IsPathRooted(target)
            || target.Contains('\\')
            || target.Contains('/');
    }

    private static IntPtr FindMainWindowForProcesses(HashSet<uint> pids, RadialItem item)
    {
        IntPtr best = IntPtr.Zero;
        var bestScore = int.MinValue;

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (!pids.Contains(pid) || !NativeMethods.IsWindowVisible(hwnd))
            {
                return true;
            }

            var len = NativeMethods.GetWindowTextLength(hwnd);
            if (len <= 0)
            {
                return true;
            }

            var sb = new StringBuilder(len + 1);
            _ = NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
            var title = sb.ToString();

            var score = 1;
            if (!string.IsNullOrWhiteSpace(item.Name) &&
                title.Contains(item.Name, StringComparison.OrdinalIgnoreCase))
            {
                score += 10;
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = hwnd;
            }

            return true;
        }, IntPtr.Zero);

        return best;
    }

    private static void FocusWindow(IntPtr hwnd)
    {
        if (NativeMethods.IsIconic(hwnd))
        {
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
        }
        else
        {
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);
        }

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
}
