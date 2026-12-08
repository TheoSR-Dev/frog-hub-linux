using System;
using System.IO;
using FrogHub.Services;
using Xunit;

namespace FrogHub.Tests;

public class ClipboardHistoryServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"froghub_clip_{Guid.NewGuid():N}");

    [Fact]
    public void RecordTogglePinAndTrim_PreservesPinnedAndCapsUnpinned()
    {
        var path = Path.Combine(_tempDir, "clipboard.json");
        using var svc = new ClipboardHistoryService(path, maxUnpinned: 5);

        var first = svc.RecordClipboardText("Premier élément important", suppressToast: true);
        Assert.NotNull(first);
        svc.TogglePin(first.Id);

        for (var i = 0; i < 7; i++)
        {
            svc.RecordClipboardText($"Copie {i} texte", suppressToast: true);
        }

        var entries = svc.GetEntries();
        Assert.Equal(6, entries.Count); // 1 pinned + 5 unpinned max
        Assert.Contains(entries, e => e.Id == first.Id && e.IsPinned);
    }

    [Fact]
    public void SuppressNext_SkipsImmediateMatchingRecord()
    {
        var path = Path.Combine(_tempDir, "clipboard.json");
        using var svc = new ClipboardHistoryService(path, maxUnpinned: 5);

        svc.SuppressNext("Secret interne");
        var skipped = svc.RecordClipboardText("Secret interne");
        Assert.Null(skipped);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
