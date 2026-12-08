using System;
using System.IO;
using System.Linq;
using FrogHub.Models;
using FrogHub.Services;
using Xunit;

namespace FrogHub.Tests;

public class UniversalSearchServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"froghub_search_{Guid.NewGuid():N}");

    [Fact]
    public void Search_MathPrefix_ReturnsCalculatorResultOnly()
    {
        var svc = new UniversalSearchService();
        var cfg = new FrogConfig();

        var results = svc.Search(cfg, "= 6 * 7");

        Assert.Single(results);
        Assert.Equal(UniversalSearchKind.Calculator, results[0].Kind);
        Assert.Equal("42", results[0].Payload);
    }

    [Fact]
    public void Search_AppWorkspaceAndObsidianNotes_FindsAllMatches()
    {
        var vault = Path.Combine(_tempDir, "Vault");
        Directory.CreateDirectory(Path.Combine(vault, "Physique"));
        Directory.CreateDirectory(Path.Combine(vault, ".obsidian"));
        File.WriteAllText(Path.Combine(vault, "Physique", "Chapitre 4.md"), "# Chapitre 4");
        File.WriteAllText(Path.Combine(vault, ".obsidian", "config.md"), "hidden");

        var cfg = new FrogConfig { ObsidianVaultPath = vault };
        var svc = new UniversalSearchService();

        var appHits = svc.Search(cfg, "Discord");
        Assert.Contains(appHits, h => h.Kind == UniversalSearchKind.App && h.Title == "Discord");

        var modeHits = svc.Search(cfg, "Cours");
        Assert.Contains(modeHits, h => h.Kind == UniversalSearchKind.Workspace && h.Workspace?.Id == "cours");

        var noteHits = svc.Search(cfg, "Chapitre 4");
        Assert.Contains(noteHits, h => h.Kind == UniversalSearchKind.ObsidianNote && h.Title == "Chapitre 4");
        Assert.DoesNotContain(noteHits, h => h.Subtitle.Contains(".obsidian"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
