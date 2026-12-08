using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FrogHub.Models;

namespace FrogHub.Services;

/// <summary>
/// Provides instant sub-millisecond search across math expressions, Workspaces, radial apps,
/// Obsidian vault markdown notes (cached 30s), and F.R.O.G. hub commands.
/// </summary>
public sealed class UniversalSearchService
{
    private readonly object _cacheSync = new();
    private List<(string Name, string RelativePath, string FullPath)> _cachedNotes = [];
    private string? _cachedVault;
    private DateTime _cacheExpiresUtc = DateTime.MinValue;

    public static IReadOnlyList<(string Id, string Title, string Subtitle, string Badge)> BuiltInCommands { get; } =
    [
        ("cmd_center", "Command Center F.R.O.G.", "Basculer la vue étendue (jauges, modes, presse-papiers)", "CMD"),
        ("pomodoro_25", "Pomodoro 25 min", "Démarrer une session de concentration 25 minutes", "TIMER"),
        ("capture", "Capture d'écran (Ctrl+Shift+S)", "Capturer une zone pour l'analyse IA", "VISION"),
        ("lmstudio_start", "Démarrer LM Studio", "Lancer le serveur local sur :1234", "LLM"),
        ("antigravity", "Ouvrir Antigravity", "Basculer vers l'agent de développement Antigravity", "AGENT"),
        ("settings", "Réglages F.R.O.G.", "Configurer roues radiales, modes, raccourcis et coffre", "CONFIG")
    ];

    public IReadOnlyList<UniversalSearchResult> Search(FrogConfig config, string? query, int maxResults = 8)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var trimmed = query.Trim();
        var results = new List<UniversalSearchResult>();

        // 1. Live math calculation (with explicit '=' prefix OR bare valid formula containing operators)
        var looksLikeCalc = trimmed.StartsWith('=') ||
            (trimmed.Any(char.IsDigit) && trimmed.IndexOfAny(['+', '-', '*', '/', '^', '(', ')']) >= 0);
        if (looksLikeCalc && MathExpressionEvaluator.TryEvaluate(trimmed, out _, out var formatted))
        {
            results.Add(new UniversalSearchResult
            {
                Kind = UniversalSearchKind.Calculator,
                Title = $"= {formatted}",
                Subtitle = "Cliquer ou Entrée pour copier le résultat",
                Badge = "CALC",
                Payload = formatted
            });
        }

        if (trimmed.StartsWith('='))
        {
            return results;
        }

        // 2. Workspaces
        foreach (var ws in config.Workspaces)
        {
            if (ws.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                ws.Subtitle.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new UniversalSearchResult
                {
                    Kind = UniversalSearchKind.Workspace,
                    Title = $"Mode {ws.Name}",
                    Subtitle = ws.Subtitle,
                    Badge = "MODE",
                    Payload = ws.Id,
                    Workspace = ws
                });
            }
        }

        // 3. Apps from radial wheels
        foreach (var app in config.GetAllApps())
        {
            if (app.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new UniversalSearchResult
                {
                    Kind = UniversalSearchKind.App,
                    Title = app.Name,
                    Subtitle = "Ouvrir / mettre au premier plan",
                    Badge = "APP",
                    Payload = app.Name,
                    AppItem = app
                });
            }
        }

        // 4. Built-in hub commands
        foreach (var cmd in BuiltInCommands)
        {
            if (cmd.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                cmd.Subtitle.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new UniversalSearchResult
                {
                    Kind = UniversalSearchKind.Command,
                    Title = cmd.Title,
                    Subtitle = cmd.Subtitle,
                    Badge = cmd.Badge,
                    Payload = cmd.Id
                });
            }
        }

        // 5. Obsidian notes
        var notes = GetObsidianNotes(config);
        foreach (var note in notes)
        {
            if (note.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                note.RelativePath.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new UniversalSearchResult
                {
                    Kind = UniversalSearchKind.ObsidianNote,
                    Title = note.Name,
                    Subtitle = note.RelativePath,
                    Badge = "NOTE",
                    Payload = note.FullPath
                });
            }
        }

        return results.Take(Math.Max(1, maxResults)).ToList();
    }

    public IReadOnlyList<(string Name, string RelativePath, string FullPath)> GetObsidianNotes(FrogConfig config)
    {
        var vault = ConfigService.ResolveObsidianVaultPath(config);
        if (string.IsNullOrWhiteSpace(vault) || !Directory.Exists(vault))
        {
            return [];
        }

        lock (_cacheSync)
        {
            if (string.Equals(_cachedVault, vault, StringComparison.OrdinalIgnoreCase) &&
                DateTime.UtcNow < _cacheExpiresUtc)
            {
                return _cachedNotes;
            }

            var list = new List<(string Name, string RelativePath, string FullPath)>();
            try
            {
                foreach (var file in Directory.EnumerateFiles(vault, "*.md", SearchOption.AllDirectories))
                {
                    if (file.Contains(@"\.obsidian\", StringComparison.OrdinalIgnoreCase) ||
                        file.Contains("/.obsidian/", StringComparison.OrdinalIgnoreCase) ||
                        file.EndsWith(".excalidraw.md", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var rel = Path.GetRelativePath(vault, file);
                    var name = Path.GetFileNameWithoutExtension(file);
                    list.Add((name, rel, file));
                }

                list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to enumerate Obsidian vault notes", ex);
            }

            _cachedVault = vault;
            _cachedNotes = list;
            _cacheExpiresUtc = DateTime.UtcNow.AddSeconds(30);
            return _cachedNotes;
        }
    }

    public void InvalidateCache()
    {
        lock (_cacheSync)
        {
            _cacheExpiresUtc = DateTime.MinValue;
        }
    }
}
