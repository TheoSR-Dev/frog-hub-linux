using System;
using System.IO;
using System.Threading.Tasks;
using FrogHub.Models;
using FrogHub.Services;
using Xunit;

namespace FrogHub.Tests;

public class ActionExecutorTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"froghub_exec_{Guid.NewGuid():N}");

    [Fact]
    public void WriteObsidianNote_CreatesMarkdownInInbox()
    {
        var vault = Path.Combine(_tempDir, "Vault");
        var written = ActionExecutor.WriteObsidianNote(vault, "Inbox", "Physique", "Revoir loi de Coulomb.");

        Assert.True(File.Exists(written));
        Assert.Contains("Revoir loi de Coulomb.", File.ReadAllText(written));
    }

    [Fact]
    public void ExecuteFileSort_CategorizesFiles()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "schema.png"), "img");
        File.WriteAllText(Path.Combine(_tempDir, "cours.md"), "doc");

        var res = ActionExecutor.ExecuteFileSort(new ProposedAction
        {
            Type = "file_sort",
            Args = new() { ["directory"] = _tempDir }
        });

        Assert.True(res.Success);
        Assert.True(File.Exists(Path.Combine(_tempDir, "Images", "schema.png")));
        Assert.True(File.Exists(Path.Combine(_tempDir, "Documents", "cours.md")));
    }

    [Fact]
    public async Task ExecutePowerShellAsync_RunsEncodedCommand()
    {
        var res = await ActionExecutor.ExecutePowerShellAsync(new ProposedAction
        {
            Type = "run_powershell",
            Args = new() { ["command"] = "Write-Output 'FROG_OK'" }
        });

        Assert.True(res.Success);
        Assert.Contains("FROG_OK", res.Message);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
