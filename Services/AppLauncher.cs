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
/// Launches or focuses applications, Antigravity, Obsidian files, and LM Studio across Windows and Linux.
/// </summary>
public static class AppLauncher
{
    private static readonly string[] LinuxTerminalFallbacks =
        ["konsole", "kitty", "alacritty", "ghostty", "wezterm", "gnome-terminal", "xfce4-terminal", "foot", "xterm"];

    private static readonly string[] LinuxFileManagerFallbacks =
        ["dolphin", "nautilus", "thunar", "nemo", "pcmanfm", "caja"];

    private static readonly string[] LinuxBrowserFallbacks =
        ["opera", "firefox", "chromium", "google-chrome", "brave", "vivaldi"];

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
        if (OperatingSystem.IsWindows())
        {
            return LaunchOrFocusWindows(item);
        }

        return LaunchOrFocusLinux(item);
    }

    private static bool LaunchOrFocusWindows(RadialItem item)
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
                    PlatformProcess.OpenWithShell(item.FocusFallbackUri);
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

    private static bool LaunchOrFocusLinux(RadialItem item)
    {
        try
        {
            if (TryFocusLinuxWindow(item))
            {
                return true;
            }

            var exe = ConfigService.ResolvePath(item.Executable);
            if (string.IsNullOrWhiteSpace(exe))
            {
                Logger.Error($"Executable not configured for '{item.Name}'");
                return false;
            }

            if (exe.Contains("://", StringComparison.Ordinal))
            {
                return PlatformProcess.OpenWithShell(exe);
            }

            // Resolve executable directly, via PATH, or smart desktop fallbacks for generic tools.
            var resolved = ResolveLinuxExecutable(exe, item);
            if (string.IsNullOrWhiteSpace(resolved))
            {
                if (!string.IsNullOrWhiteSpace(item.FocusFallbackUri))
                {
                    return PlatformProcess.OpenWithShell(item.FocusFallbackUri);
                }

                // Special fallback for file explorer -> xdg-open home directory
                if (item.Name.Contains("Explor", StringComparison.OrdinalIgnoreCase))
                {
                    return PlatformProcess.OpenWithShell(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                }

                Logger.Error($"Executable not found for '{item.Name}': '{exe}'");
                return false;
            }

            var psi = new ProcessStartInfo(resolved)
            {
                UseShellExecute = false,
                CreateNoWindow = false,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };

            foreach (var arg in PlatformProcess.SplitCommandArguments(item.Arguments))
            {
                psi.ArgumentList.Add(arg);
            }

            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to launch or focus '{item.Name}' on Linux", ex);
            return false;
        }
    }

    private static string? ResolveLinuxExecutable(string exe, RadialItem item)
    {
        if (ShouldRequireFileExists(exe))
        {
            return File.Exists(exe) ? exe : null;
        }

        var direct = PlatformProcess.FindExecutable(exe);
        if (!string.IsNullOrWhiteSpace(direct))
        {
            return direct;
        }

        if (item.Name.Contains("Terminal", StringComparison.OrdinalIgnoreCase))
        {
            return PlatformProcess.FindExecutable(LinuxTerminalFallbacks);
        }

        if (item.Name.Contains("Explor", StringComparison.OrdinalIgnoreCase))
        {
            return PlatformProcess.FindExecutable(LinuxFileManagerFallbacks);
        }

        if (item.Name.Equals("Opera", StringComparison.OrdinalIgnoreCase))
        {
            return PlatformProcess.FindExecutable(LinuxBrowserFallbacks);
        }

        return null;
    }

    private static bool TryFocusLinuxWindow(RadialItem item)
    {
        var query = !string.IsNullOrWhiteSpace(item.ProcessName) ? item.ProcessName : item.Name;
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        // Only attempt to focus if a matching process appears to be running.
        var running = Process.GetProcesses().Any(p =>
        {
            try
            {
                return p.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
            finally
            {
                p.Dispose();
            }
        });

        if (!running)
        {
            return false;
        }

        // KDE Wayland: kdotool
        var kdotool = PlatformProcess.FindExecutable("kdotool");
        if (PlatformProcess.IsKdeSession && !string.IsNullOrWhiteSpace(kdotool))
        {
            var (code, stdout, _) = PlatformProcess.RunCommand(kdotool, ["search", "--class", query], timeoutMs: 1500);
            var winId = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            if (code == 0 && !string.IsNullOrWhiteSpace(winId))
            {
                var (actCode, _, _) = PlatformProcess.RunCommand(kdotool, ["windowactivate", winId], timeoutMs: 1500);
                if (actCode == 0)
                {
                    return true;
                }
            }
        }

        // X11: wmctrl / xdotool
        if (!PlatformProcess.IsWaylandSession)
        {
            var wmctrl = PlatformProcess.FindExecutable("wmctrl");
            if (!string.IsNullOrWhiteSpace(wmctrl))
            {
                var (code, _, _) = PlatformProcess.RunCommand(wmctrl, ["-x", "-a", query], timeoutMs: 1500);
                if (code == 0)
                {
                    return true;
                }
            }

            var xdotool = PlatformProcess.FindExecutable("xdotool");
            if (!string.IsNullOrWhiteSpace(xdotool))
            {
                var (code, stdout, _) = PlatformProcess.RunCommand(xdotool, ["search", "--onlyvisible", "--class", query], timeoutMs: 1500);
                var winId = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
                if (code == 0 && !string.IsNullOrWhiteSpace(winId))
                {
                    var (actCode, _, _) = PlatformProcess.RunCommand(xdotool, ["windowactivate", winId], timeoutMs: 1500);
                    if (actCode == 0)
                    {
                        return true;
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(item.FocusFallbackUri))
        {
            return PlatformProcess.OpenWithShell(item.FocusFallbackUri);
        }

        return false;
    }

    public static bool LaunchOrFocusAntigravity(FrogConfig config)
    {
        var configured = FindApp(config, "Antigravity");
        var entry = configured ?? new RadialItem
        {
            Name = "Antigravity",
            Executable = config.AntigravityExecutable,
            ProcessName = OperatingSystem.IsWindows() ? "Antigravity" : "antigravity"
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
                    return PlatformProcess.OpenWithShell(uri);
                }
            }

            return PlatformProcess.OpenWithShell(fullPath);
        }
        catch (Exception ex)
        {
            Logger.Error($"OpenObsidianFile failed for '{fullPath}'", ex);
            return false;
        }
    }

    public static async Task<(bool Started, string Message)> StartLmStudioServerAsync(FrogConfig config)
    {
        var cliPath = PlatformProcess.FindExecutable(
            config.LmsCliPath,
            "lms",
            "~/.lmstudio/bin/lms",
            "~/.cache/lm-studio/bin/lms");

        if (!string.IsNullOrWhiteSpace(cliPath) && File.Exists(cliPath))
        {
            try
            {
                var (exitCode, _, _) = await PlatformProcess.RunCommandAsync(cliPath, ["server", "start"], timeoutMs: 15000).ConfigureAwait(false);
                if (exitCode == 0)
                {
                    return (true, "Serveur LM Studio démarré via `lms`.");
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
            ProcessName = OperatingSystem.IsWindows() ? "LM Studio" : "lm-studio"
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
