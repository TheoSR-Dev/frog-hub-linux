using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using FrogHub.Models;

namespace FrogHub.Services;

/// <summary>
/// Loads and saves FrogConfig with first-run migration from RadialTray and JarvisTray,
/// plus automatic Obsidian vault discovery.
/// </summary>
public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string AppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FrogHub");

    public static string ConfigFilePath => Path.Combine(AppDataDirectory, "config.json");

    public static string ClipboardHistoryFilePath => Path.Combine(AppDataDirectory, "clipboard.json");

    private static string DefaultRadialConfigPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RadialTray", "config.json");

    private static string DefaultJarvisConfigPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JarvisTray", "config.json");

    public string ConfigPath { get; }
    private readonly string? _radialConfigPath;
    private readonly string? _jarvisConfigPath;

    public ConfigService(
        string? configFilePath = null,
        string? radialConfigPath = null,
        string? jarvisConfigPath = null)
    {
        ConfigPath = string.IsNullOrWhiteSpace(configFilePath) ? ConfigFilePath : configFilePath;
        _radialConfigPath = radialConfigPath ?? (string.IsNullOrWhiteSpace(configFilePath) ? DefaultRadialConfigPath : null);
        _jarvisConfigPath = jarvisConfigPath ?? (string.IsNullOrWhiteSpace(configFilePath) ? DefaultJarvisConfigPath : null);
    }

    public FrogConfig LoadOrCreate()
    {
        FrogConfig? config = null;
        try
        {
            if (File.Exists(ConfigPath))
            {
                var raw = File.ReadAllText(ConfigPath);
                config = JsonSerializer.Deserialize<FrogConfig>(raw, JsonOptions);
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to read config '{ConfigPath}', falling back to defaults.", ex);
        }

        var isFirstRun = config is null;
        config ??= new FrogConfig();

        NormalizeAndMigrate(config, isFirstRun);

        if (isFirstRun || !File.Exists(ConfigPath))
        {
            Save(config);
        }

        return config;
    }

    public void Save(FrogConfig config)
    {
        try
        {
            var dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(ConfigPath, json);
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to save config '{ConfigPath}'", ex);
        }
    }

    private void NormalizeAndMigrate(FrogConfig config, bool isFirstRun)
    {
        if (isFirstRun)
        {
            TryImportRadialTray(config, _radialConfigPath);
            TryImportJarvisTray(config, _jarvisConfigPath);
        }

        if (config.Wheels is null || config.Wheels.Count == 0)
        {
            config.Wheels = FrogConfig.CreateDefaultWheels();
        }

        if (config.Workspaces is null || config.Workspaces.Count == 0)
        {
            config.Workspaces = FrogConfig.CreateDefaultWorkspaces();
        }

        if (string.IsNullOrWhiteSpace(config.LmStudioBaseUrl))
        {
            config.LmStudioBaseUrl = "http://localhost:1234/v1";
        }

        if (config.LlmTimeoutSeconds <= 0)
        {
            config.LlmTimeoutSeconds = 90;
        }

        if (config.MaxClipboardHistory <= 0)
        {
            config.MaxClipboardHistory = 20;
        }

        if (string.IsNullOrWhiteSpace(config.TextHudHotkey))
        {
            config.TextHudHotkey = "Ctrl+Shift+Space";
        }

        if (config.SecondaryTextHudHotkey is null)
        {
            config.SecondaryTextHudHotkey = "Alt+J";
        }

        if (string.IsNullOrWhiteSpace(config.PushToTalkHotkey))
        {
            config.PushToTalkHotkey = "Ctrl+Alt+Space";
        }

        if (string.IsNullOrWhiteSpace(config.CaptureHotkey))
        {
            config.CaptureHotkey = "Ctrl+Shift+S";
        }

        if (config.RadialHotkey is null)
        {
            config.RadialHotkey = "Alt+R";
        }

        if (string.IsNullOrWhiteSpace(config.ObsidianVaultPath))
        {
            var detected = DetectObsidianVaultPath();
            if (!string.IsNullOrWhiteSpace(detected))
            {
                config.ObsidianVaultPath = detected;
            }
        }

        // Reuse already-downloaded Whisper GGML model from JarvisTray if FrogHub doesn't have one yet.
        var frogWhisper = ResolvePath(config.WhisperModelPath);
        if (!string.IsNullOrWhiteSpace(frogWhisper) && !File.Exists(frogWhisper))
        {
            var legacyWhisper = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "JarvisTray", "models", "whisper", "ggml-base.bin");
            if (File.Exists(legacyWhisper))
            {
                config.WhisperModelPath = @"%LOCALAPPDATA%\JarvisTray\models\whisper\ggml-base.bin";
            }
        }
    }

    internal static void TryImportRadialTray(FrogConfig config, string? radialConfigPath)
    {
        if (string.IsNullOrWhiteSpace(radialConfigPath) || !File.Exists(radialConfigPath))
        {
            return;
        }

        try
        {
            var raw = File.ReadAllText(radialConfigPath);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            if (root.TryGetProperty("TriggerMode", out var modeProp) &&
                modeProp.ValueKind == JsonValueKind.String &&
                Enum.TryParse<TriggerMode>(modeProp.GetString(), ignoreCase: true, out var parsedMode))
            {
                config.RadialTriggerMode = parsedMode;
            }

            if (root.TryGetProperty("HoldDelayMs", out var holdProp) && holdProp.TryGetInt32(out var holdMs) && holdMs > 0)
            {
                config.RadialHoldDelayMs = Math.Clamp(holdMs, 80, 1500);
            }

            if (root.TryGetProperty("Enabled", out var enabledProp) &&
                enabledProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                config.RadialEnabled = enabledProp.GetBoolean();
            }

            if (root.TryGetProperty("RestrictToShellSurfaces", out var shellProp) &&
                shellProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                config.RadialRestrictToShellSurfaces = shellProp.GetBoolean();
            }

            if (root.TryGetProperty("Wheels", out var wheelsProp) && wheelsProp.ValueKind == JsonValueKind.Array)
            {
                var importedWheels = JsonSerializer.Deserialize<List<RadialWheel>>(wheelsProp.GetRawText(), JsonOptions);
                if (importedWheels is { Count: > 0 })
                {
                    config.Wheels = importedWheels;
                }
            }
            else if (root.TryGetProperty("Items", out var itemsProp) && itemsProp.ValueKind == JsonValueKind.Array)
            {
                var importedItems = JsonSerializer.Deserialize<List<RadialItem>>(itemsProp.GetRawText(), JsonOptions);
                if (importedItems is { Count: > 0 })
                {
                    config.Wheels = [new RadialWheel { Name = "Principal", Items = importedItems }];
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to migrate RadialTray config", ex);
        }
    }

    internal static void TryImportJarvisTray(FrogConfig config, string? jarvisConfigPath)
    {
        if (string.IsNullOrWhiteSpace(jarvisConfigPath) || !File.Exists(jarvisConfigPath))
        {
            return;
        }

        try
        {
            var raw = File.ReadAllText(jarvisConfigPath);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            if (TryGetNonEmptyString(root, "LmStudioBaseUrl", out var url)) config.LmStudioBaseUrl = url;
            if (TryGetNonEmptyString(root, "PreferredModel", out var model)) config.PreferredModel = model;
            if (root.TryGetProperty("LlmTimeoutSeconds", out var toProp) && toProp.TryGetInt32(out var to) && to > 0)
                config.LlmTimeoutSeconds = Math.Clamp(to, 10, 300);

            if (TryGetNonEmptyString(root, "TextHudHotkey", out var th)) config.TextHudHotkey = th;
            if (TryGetNonEmptyString(root, "SecondaryTextHudHotkey", out var sth)) config.SecondaryTextHudHotkey = sth;
            if (TryGetNonEmptyString(root, "PushToTalkHotkey", out var ptt)) config.PushToTalkHotkey = ptt;
            if (TryGetNonEmptyString(root, "CaptureHotkey", out var cap)) config.CaptureHotkey = cap;

            if (TryGetNonEmptyString(root, "WhisperLanguage", out var lang)) config.WhisperLanguage = lang;
            if (TryGetNonEmptyString(root, "WhisperModelPath", out var wp)) config.WhisperModelPath = wp;
            if (TryGetNonEmptyString(root, "PiperExecutablePath", out var pe)) config.PiperExecutablePath = pe;
            if (TryGetNonEmptyString(root, "PiperModelPath", out var pm)) config.PiperModelPath = pm;

            if (TryGetNonEmptyString(root, "ObsidianVaultPath", out var ov)) config.ObsidianVaultPath = ov;
            if (TryGetNonEmptyString(root, "ObsidianInboxFolder", out var oi)) config.ObsidianInboxFolder = oi;
            if (TryGetNonEmptyString(root, "AntigravityExecutable", out var ag)) config.AntigravityExecutable = ag;
            if (TryGetNonEmptyString(root, "VsCodeExecutable", out var vsc)) config.VsCodeExecutable = vsc;
            if (TryGetNonEmptyString(root, "TerminalExecutable", out var term)) config.TerminalExecutable = term;
            if (TryGetNonEmptyString(root, "LmStudioExecutable", out var lmsExe)) config.LmStudioExecutable = lmsExe;
            if (TryGetNonEmptyString(root, "LmsCliPath", out var lmsCli)) config.LmsCliPath = lmsCli;

            if (root.TryGetProperty("AutoShowOnClipboard", out var cbProp) && cbProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                config.AutoShowOnClipboard = cbProp.GetBoolean();
            if (root.TryGetProperty("AutoShowOnTopEdgeDrag", out var topProp) && topProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                config.AutoShowOnTopEdgeDrag = topProp.GetBoolean();
            if (root.TryGetProperty("SpeakOnVoiceTrigger", out var svProp) && svProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                config.SpeakOnVoiceTrigger = svProp.GetBoolean();
            if (root.TryGetProperty("SpeakOnTextTrigger", out var stProp) && stProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                config.SpeakOnTextTrigger = stProp.GetBoolean();
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to migrate JarvisTray config", ex);
        }
    }

    private static bool TryGetNonEmptyString(JsonElement root, string name, out string value)
    {
        value = string.Empty;
        if (root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            var s = prop.GetString();
            if (!string.IsNullOrWhiteSpace(s))
            {
                value = s;
                return true;
            }
        }

        return false;
    }

    public static string? ResolveObsidianVaultPath(FrogConfig config)
    {
        var explicitPath = ResolvePath(config.ObsidianVaultPath);
        if (!string.IsNullOrWhiteSpace(explicitPath) && Directory.Exists(explicitPath))
        {
            return explicitPath;
        }

        return DetectObsidianVaultPath();
    }

    public static string? DetectObsidianVaultPath()
    {
        var candidates = new List<string>
        {
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "obsidian",
                "obsidian.json")
        };

        if (OperatingSystem.IsLinux())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            candidates.Add(Path.Combine(home, ".config", "obsidian", "obsidian.json"));
            candidates.Add(Path.Combine(home, ".var", "app", "md.obsidian.Obsidian", "config", "obsidian", "obsidian.json"));
        }

        foreach (var obsidianJson in candidates.Distinct(StringComparer.Ordinal))
        {
            var found = TryReadObsidianVaultFromJson(obsidianJson);
            if (!string.IsNullOrWhiteSpace(found))
            {
                return found;
            }
        }

        return null;
    }

    private static string? TryReadObsidianVaultFromJson(string obsidianJson)
    {
        try
        {
            if (!File.Exists(obsidianJson))
            {
                return null;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(obsidianJson));
            if (!doc.RootElement.TryGetProperty("vaults", out var vaults) || vaults.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? fallback = null;
            foreach (var vault in vaults.EnumerateObject())
            {
                if (vault.Value.TryGetProperty("path", out var pathProp) && pathProp.ValueKind == JsonValueKind.String)
                {
                    var path = pathProp.GetString();
                    if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                    {
                        if (vault.Value.TryGetProperty("open", out var openProp) &&
                            openProp.ValueKind == JsonValueKind.True)
                        {
                            return path;
                        }

                        fallback ??= path;
                    }
                }
            }

            return fallback;
        }
        catch
        {
            return null;
        }
    }

    public static string ResolvePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var path = raw.Trim();

        if (!OperatingSystem.IsWindows())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            if (path == "~")
            {
                path = home;
            }
            else if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            {
                path = Path.Combine(home, path[2..]);
            }

            path = path
                .Replace("%LOCALAPPDATA%", localAppData, StringComparison.OrdinalIgnoreCase)
                .Replace("%APPDATA%", appData, StringComparison.OrdinalIgnoreCase)
                .Replace("%USERPROFILE%", home, StringComparison.OrdinalIgnoreCase)
                .Replace("$HOME", home, StringComparison.Ordinal);

            if (path.Contains('\\') && !path.Contains("://", StringComparison.Ordinal))
            {
                path = path.Replace('\\', '/');
            }
        }

        return Environment.ExpandEnvironmentVariables(path);
    }
}
