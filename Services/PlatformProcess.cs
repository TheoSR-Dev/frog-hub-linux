using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FrogHub.Services;

/// <summary>
/// Cross-platform process, PATH resolution, and shell open helpers for Linux and Windows.
/// </summary>
public static class PlatformProcess
{
    private static readonly ConcurrentDictionary<string, string?> PathCache = new(StringComparer.Ordinal);

    public static bool IsWaylandSession =>
        OperatingSystem.IsLinux() &&
        (string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase) ||
         !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")));

    public static bool IsKdeSession =>
        OperatingSystem.IsLinux() &&
        (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")?.Contains("KDE", StringComparison.OrdinalIgnoreCase) == true);

    public static string? FindExecutable(params string[] candidates)
    {
        foreach (var raw in candidates)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var candidate = ConfigService.ResolvePath(raw);
            if (Path.IsPathRooted(candidate))
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                continue;
            }

            var found = PathCache.GetOrAdd(candidate, ResolveInPath);
            if (!string.IsNullOrEmpty(found))
            {
                return found;
            }
        }

        return null;
    }

    private static string? ResolveInPath(string commandName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            dirs.AddRange(pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        }

        if (OperatingSystem.IsLinux())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            dirs.Add(Path.Combine(home, ".local", "bin"));
            dirs.Add("/usr/local/bin");
            dirs.Add("/usr/bin");
        }

        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT")?.Split(';', StringSplitOptions.RemoveEmptyEntries) ?? [".exe", ".cmd", ".bat"])
            : [string.Empty];

        foreach (var dir in dirs.Distinct(StringComparer.Ordinal))
        {
            try
            {
                foreach (var ext in extensions)
                {
                    var name = !string.IsNullOrEmpty(ext) && !commandName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
                        ? commandName + ext
                        : commandName;
                    var full = Path.Combine(dir, name);
                    if (File.Exists(full))
                    {
                        return full;
                    }
                }
            }
            catch
            {
                // Ignore inaccessible PATH entries.
            }
        }

        return null;
    }

    public static bool OpenWithShell(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                return true;
            }

            if (OperatingSystem.IsLinux())
            {
                var xdgOpen = FindExecutable("xdg-open") ?? "xdg-open";
                var psi = new ProcessStartInfo(xdgOpen)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add(target);
                Process.Start(psi);
                return true;
            }

            if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("open")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add(target);
                Process.Start(psi);
                return true;
            }

            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"PlatformProcess.OpenWithShell failed for '{target}'", ex);
            return false;
        }
    }

    public static (int ExitCode, string Stdout, string Stderr) RunCommand(
        string fileName,
        IReadOnlyList<string> args,
        int timeoutMs = 4000,
        string? stdinText = null)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = stdinText is not null
            };
            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return (-1, string.Empty, "Failed to start process.");
            }

            if (stdinText is not null)
            {
                proc.StandardInput.Write(stdinText);
                proc.StandardInput.Close();
            }

            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();

            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return (-1, string.Empty, "Timeout");
            }

            return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
        }
        catch (Exception ex)
        {
            return (-1, string.Empty, ex.Message);
        }
    }

    public static async Task<(int ExitCode, string Stdout, string Stderr)> RunCommandAsync(
        string fileName,
        IReadOnlyList<string> args,
        int timeoutMs = 15000,
        CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return (-1, string.Empty, "Failed to start process.");
            }

            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            var waitTask = proc.WaitForExitAsync(ct);

            var completed = await Task.WhenAny(waitTask, Task.Delay(timeoutMs, ct)).ConfigureAwait(false);
            if (completed != waitTask)
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                    }
                }
                catch { /* ignore */ }

                return (-1, string.Empty, "Timeout");
            }

            var stdout = await outTask.ConfigureAwait(false);
            var stderr = await errTask.ConfigureAwait(false);
            return (proc.ExitCode, stdout, stderr);
        }
        catch (Exception ex)
        {
            return (-1, string.Empty, ex.Message);
        }
    }

    public static string[] SplitCommandArguments(string? rawArgs)
    {
        if (string.IsNullOrWhiteSpace(rawArgs))
        {
            return [];
        }

        var result = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        char quoteChar = '\0';

        for (var i = 0; i < rawArgs.Length; i++)
        {
            var c = rawArgs[i];
            if (inQuotes)
            {
                if (c == quoteChar)
                {
                    inQuotes = false;
                }
                else
                {
                    sb.Append(c);
                }
            }
            else if (c is '"' or '\'')
            {
                inQuotes = true;
                quoteChar = c;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (sb.Length > 0)
                {
                    result.Add(sb.ToString());
                    sb.Clear();
                }
            }
            else
            {
                sb.Append(c);
            }
        }

        if (sb.Length > 0)
        {
            result.Add(sb.ToString());
        }

        return result.ToArray();
    }
}
