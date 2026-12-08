using System;
using Microsoft.Win32;

namespace FrogHub.Services;

/// <summary>
/// Manages HKCU Run registration for F.R.O.G. and cleans up legacy RadialTray/JarvisTray startup keys.
/// </summary>
public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "FROG";
    private static readonly string[] LegacyKeys = ["RadialTray", "JarvisTray"];

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(AppName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch (Exception ex)
        {
            Logger.Error("StartupManager.IsEnabled failed", ex);
            return false;
        }
    }

    public static void SetEnabled(bool enabled)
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
            Logger.Error("StartupManager.SetEnabled failed", ex);
        }
    }

    public static void CleanupLegacyStartupEntries()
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
            Logger.Error("StartupManager.CleanupLegacyStartupEntries failed", ex);
        }
    }
}
