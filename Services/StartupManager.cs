using System;
using System.IO;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace FrogHub.Services;

/// <summary>
/// Cross-platform startup manager:
/// - Windows: HKCU Run registry key + cleanup of legacy RadialTray/JarvisTray entries.
/// - Linux: XDG autostart desktop entry (~/.config/autostart/frog-hub.desktop).
/// </summary>
public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "FROG";
    private static readonly string[] LegacyKeys = ["RadialTray", "JarvisTray"];

    private static string LinuxAutostartDirectory =>
        Path.Combine(
            Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
            "autostart");

    public static string LinuxAutostartDesktopPath =>
        Path.Combine(LinuxAutostartDirectory, "frog-hub.desktop");

    public static bool IsEnabled()
    {
        if (OperatingSystem.IsWindows())
        {
            return IsEnabledWindows();
        }

        if (OperatingSystem.IsLinux())
        {
            return IsEnabledLinux();
        }

        return false;
    }

    public static void SetEnabled(bool enabled)
    {
        if (OperatingSystem.IsWindows())
        {
            SetEnabledWindows(enabled);
        }
        else if (OperatingSystem.IsLinux())
        {
            SetEnabledLinux(enabled);
        }
    }

    public static void CleanupLegacyStartupEntries()
    {
        if (OperatingSystem.IsWindows())
        {
            CleanupLegacyWindows();
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsEnabledWindows()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(AppName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch (Exception ex)
        {
            Logger.Error("StartupManager.IsEnabledWindows failed", ex);
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void SetEnabledWindows(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                return;
            }

            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exe))
                {
                    key.SetValue(AppName, $"\"{exe}\" --startup", RegistryValueKind.String);
                }
            }
            else
            {
                key.DeleteValue(AppName, throwOnMissingValue: false);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("StartupManager.SetEnabledWindows failed", ex);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void CleanupLegacyWindows()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                return;
            }

            foreach (var legacy in LegacyKeys)
            {
                key.DeleteValue(legacy, throwOnMissingValue: false);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("StartupManager.CleanupLegacyWindows failed", ex);
        }
    }

    private static bool IsEnabledLinux()
    {
        try
        {
            var path = LinuxAutostartDesktopPath;
            if (!File.Exists(path))
            {
                return false;
            }

            var content = File.ReadAllText(path);
            return !content.Contains("Hidden=true", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Logger.Error("StartupManager.IsEnabledLinux failed", ex);
            return false;
        }
    }

    private static void SetEnabledLinux(bool enabled)
    {
        try
        {
            var path = LinuxAutostartDesktopPath;
            if (!enabled)
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                return;
            }

            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                return;
            }

            Directory.CreateDirectory(LinuxAutostartDirectory);
            var desktopEntry =
                $"""
                [Desktop Entry]
                Type=Application
                Name=F.R.O.G. Hub
                Comment=Unified holographic desktop command center, AI assistant & radial app launcher
                Exec="{exe}" --startup
                Terminal=false
                Categories=Utility;
                X-GNOME-Autostart-enabled=true
                """;
            File.WriteAllText(path, desktopEntry + Environment.NewLine);
        }
        catch (Exception ex)
        {
            Logger.Error("StartupManager.SetEnabledLinux failed", ex);
        }
    }
}
