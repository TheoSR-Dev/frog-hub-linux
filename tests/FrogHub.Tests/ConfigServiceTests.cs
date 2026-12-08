using System;
using System.IO;
using System.Linq;
using FrogHub.Models;
using FrogHub.Services;
using Xunit;

namespace FrogHub.Tests;

public class ConfigServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"froghub_cfg_{Guid.NewGuid():N}");

    [Fact]
    public void LoadOrCreate_MigratesRadialTrayAndJarvisTrayOnFirstRun()
    {
        Directory.CreateDirectory(_tempDir);
        var frogPath = Path.Combine(_tempDir, "frog.json");
        var radialPath = Path.Combine(_tempDir, "radial.json");
        var jarvisPath = Path.Combine(_tempDir, "jarvis.json");

        File.WriteAllText(radialPath, """
        {
          "TriggerMode": "Hold",
          "HoldDelayMs": 300,
          "RestrictToShellSurfaces": false,
          "Wheels": [
            {
              "Name": "CustomWheel",
              "Items": [
                { "Name": "MyApp", "Executable": "C:\\app.exe", "AccentHex": "#123456" }
              ]
            }
          ]
        }
        """);

        File.WriteAllText(jarvisPath, """
        {
          "PreferredModel": "gemma-4-E4B-it",
          "ObsidianVaultPath": "C:\\Vault\\MonCoffre",
          "SecondaryTextHudHotkey": "Ctrl+F1"
        }
        """);

        var svc = new ConfigService(frogPath, radialPath, jarvisPath);
        var loaded = svc.LoadOrCreate();

        Assert.Equal(TriggerMode.Hold, loaded.RadialTriggerMode);
        Assert.Equal(300, loaded.RadialHoldDelayMs);
        Assert.False(loaded.RadialRestrictToShellSurfaces);
        Assert.Single(loaded.Wheels);
        Assert.Equal("CustomWheel", loaded.Wheels[0].Name);
        Assert.Equal("MyApp", loaded.Wheels[0].Items[0].Name);
        Assert.Equal("gemma-4-E4B-it", loaded.PreferredModel);
        Assert.Equal(@"C:\Vault\MonCoffre", loaded.ObsidianVaultPath);
        Assert.Equal("Ctrl+F1", loaded.SecondaryTextHudHotkey);
        Assert.Equal(4, loaded.Workspaces.Count);
        Assert.True(File.Exists(frogPath));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
