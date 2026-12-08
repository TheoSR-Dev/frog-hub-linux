using System;
using System.IO;
using System.Text;
using FrogHub.Models;
using FrogHub.Services;
using FrogHub.UI;
using Xunit;

namespace FrogHub.Tests;

public class LinuxPlatformTests
{
    [Fact]
    public void ParseLinuxCpuLine_ExtractsIdleAndTotal()
    {
        const string line = "cpu  1000 50 300 5000 100 0 20 0 0 0";
        var ok = SystemTelemetryService.TryParseLinuxCpuLine(line, out var idle, out var total);

        Assert.True(ok);
        Assert.Equal(5100UL, idle); // idle (5000) + iowait (100)
        Assert.Equal(6470UL, total);
    }

    [Fact]
    public void ParseLinuxMemInfo_ComputesUsedAndTotalGb()
    {
        var lines = new[]
        {
            "MemTotal:       16777216 kB", // 16 GiB
            "MemFree:         2097152 kB",
            "MemAvailable:    8388608 kB"  // 8 GiB
        };

        var (pct, usedGb, totalGb) = SystemTelemetryService.ParseLinuxMemInfo(lines);

        Assert.Equal(50.0, pct, precision: 1);
        Assert.Equal(8.0, usedGb, precision: 1);
        Assert.Equal(16.0, totalGb, precision: 1);
    }

    [Fact]
    public void CaptureSnapshot_OnLinux_ReadsRealMemory()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var telemetry = new SystemTelemetryService(useUiTimer: false);
        var snap = telemetry.CaptureSnapshot();

        Assert.True(snap.RamTotalGb > 0);
        Assert.InRange(snap.RamPercent, 0, 100);
        Assert.InRange(snap.CpuPercent, 0, 100);
    }

    [Fact]
    public void ResolvePath_ExpandsTildeAndEnvVarsOnLinux()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var resolvedTilde = ConfigService.ResolvePath("~/Documents/test.md");
        Assert.Equal(Path.Combine(home, "Documents/test.md"), resolvedTilde);

        var resolvedLocal = ConfigService.ResolvePath(@"%LOCALAPPDATA%\FrogHub\config.json");
        Assert.Contains("FrogHub/config.json", resolvedLocal);
    }

    [Fact]
    public void WrapPcmAsWav16kMono_CreatesValidRiffWaveHeader()
    {
        var pcm = new byte[3200];
        var wav = AudioCaptureService.WrapPcmAsWav16kMono(pcm);

        Assert.Equal(44 + pcm.Length, wav.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(wav, 12, 4));
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(16000, BitConverter.ToInt32(wav, 24));
    }

    [Theory]
    [InlineData(new string[0], "show-hud")]
    [InlineData(new[] { "--toggle-hud" }, "toggle-hud")]
    [InlineData(new[] { "--command-center" }, "command-center")]
    [InlineData(new[] { "--radial" }, "radial")]
    [InlineData(new[] { "--capture" }, "capture")]
    [InlineData(new[] { "--ptt-toggle" }, "ptt-toggle")]
    [InlineData(new[] { "--workspace", "DEV" }, "workspace:DEV")]
    public void BuildCommandFromArgs_MapsCliFlags(string[] args, string expected)
    {
        Assert.Equal(expected, SingleInstanceIpcService.BuildCommandFromArgs(args));
    }

    [Fact]
    public void RenderFrogPng_ProducesValidPngBytes()
    {
        var png = FrogIconFactory.RenderFrogPng(64);
        Assert.True(png.Length > 100);
        // PNG signature: 89 50 4E 47 0D 0A 1A 0A
        Assert.Equal(0x89, png[0]);
        Assert.Equal(0x50, png[1]);
        Assert.Equal(0x4E, png[2]);
        Assert.Equal(0x47, png[3]);
    }

    [Fact]
    public void AutonomyPolicy_RequiresConfirmationForRunShell()
    {
        Assert.True(AutonomyPolicy.RequiresConfirmation("run_shell"));
    }

    [Theory]
    [InlineData("Alt+J", 0x0800004A, "ALT+j", 0x6AUL)]
    [InlineData("Ctrl+Shift+Space", 0x06000020, "CTRL+SHIFT+space", 0x20UL)]
    [InlineData("Ctrl+Alt+Space", 0x0C000020, "CTRL+ALT+space", 0x20UL)]
    [InlineData("Ctrl+Shift+S", 0x06000053, "CTRL+SHIFT+s", 0x73UL)]
    [InlineData("Alt+R", 0x08000052, "ALT+r", 0x72UL)]
    [InlineData("Super+F1", 0x11000030, "LOGO+F1", 0xFFBEUL)]
    public void HotkeyBinding_ConvertsToQtXdgAndX11(string spec, int expectedQt, string expectedXdg, ulong expectedX11)
    {
        Assert.True(HotkeyBinding.TryParse(spec, out var binding));
        Assert.Equal(expectedQt, binding.ToQtKeyCode());
        Assert.Equal(expectedXdg, binding.ToXdgTrigger());
        Assert.Equal(expectedX11, binding.ToX11KeySym());
    }

    [Fact]
    public void LinuxGlobalShortcutsService_BuildsAllConfiguredSpecs()
    {
        var cfg = new FrogConfig();
        var specs = LinuxGlobalShortcutsService.BuildShortcutSpecs(cfg);

        Assert.Equal(5, specs.Count);
        Assert.Contains(specs, s => s.Id == LinuxGlobalShortcutsService.ActionHudPrimary);
        Assert.Contains(specs, s => s.Id == LinuxGlobalShortcutsService.ActionHudSecondary);
        Assert.Contains(specs, s => s.Id == LinuxGlobalShortcutsService.ActionPushToTalk);
        Assert.Contains(specs, s => s.Id == LinuxGlobalShortcutsService.ActionCapture);
        Assert.Contains(specs, s => s.Id == LinuxGlobalShortcutsService.ActionRadial);
    }
}
