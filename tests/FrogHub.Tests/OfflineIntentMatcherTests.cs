using FrogHub.Models;
using FrogHub.Services;
using Xunit;

namespace FrogHub.Tests;

public class OfflineIntentMatcherTests
{
    private readonly FrogConfig _config = new();

    [Fact]
    public void TryMatch_OpenApp_MatchesConfiguredApp()
    {
        var resp = OfflineIntentMatcher.TryMatch(_config, "ouvre discord", []);

        Assert.NotNull(resp);
        Assert.Single(resp.Actions);
        Assert.Equal("launch_app", resp.Actions[0].Type);
        Assert.Equal("Discord", resp.Actions[0].Args["app"]);
        Assert.False(resp.Actions[0].RequiresConfirmation);
    }

    [Fact]
    public void TryMatch_WorkspaceMode_MatchesCours()
    {
        var resp = OfflineIntentMatcher.TryMatch(_config, "mode cours", []);

        Assert.NotNull(resp);
        Assert.Single(resp.Actions);
        Assert.Equal("launch_workspace", resp.Actions[0].Type);
        Assert.Equal("COURS", resp.Actions[0].Args["workspace"]);
    }

    [Fact]
    public void TryMatch_Pomodoro_CreatesPomodoroAction()
    {
        var resp = OfflineIntentMatcher.TryMatch(_config, "pomodoro 25 Physique", []);

        Assert.NotNull(resp);
        Assert.Single(resp.Actions);
        Assert.Equal("start_pomodoro", resp.Actions[0].Type);
        Assert.Equal("25", resp.Actions[0].Args["minutes"]);
        Assert.Equal("Physique", resp.Actions[0].Args["label"]);
    }

    [Fact]
    public void TryMatch_Calculation_CopiesResult()
    {
        var resp = OfflineIntentMatcher.TryMatch(_config, "= 15 * 4", []);

        Assert.NotNull(resp);
        Assert.Single(resp.Actions);
        Assert.Equal("copy_text", resp.Actions[0].Type);
        Assert.Equal("60", resp.Actions[0].Args["text"]);
    }

    [Theory]
    [InlineData("annoter mes schémas dans obsidian")]
    [InlineData("annoter mes schamas dans obsidian")]
    public void TryMatch_ObsidianSchemaEdit_EscalatesToAntigravity(string prompt)
    {
        var tempVault = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"frog_vault_{System.Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(tempVault);
        try
        {
            var cfg = new FrogConfig { ObsidianVaultPath = tempVault };

            var resp = OfflineIntentMatcher.TryMatch(cfg, prompt, []);

            Assert.NotNull(resp);
            Assert.True(resp.EscalateToAntigravity);
            Assert.Empty(resp.Actions);
            Assert.Contains(cfg.ObsidianVaultPath, resp.AntigravityPrompt);
        }
        finally
        {
            if (System.IO.Directory.Exists(tempVault))
            {
                System.IO.Directory.Delete(tempVault, recursive: true);
            }
        }
    }

    [Fact]
    public void TryMatch_QuickObsidianNote_IsNotEscalated()
    {
        var resp = OfflineIntentMatcher.TryMatch(_config, "note obsidian: Penser au TP", []);

        Assert.NotNull(resp);
        Assert.False(resp.EscalateToAntigravity);
        Assert.Single(resp.Actions);
        Assert.Equal("obsidian_quick_note", resp.Actions[0].Type);
    }

    [Fact]
    public void TryMatch_WithImageAttachment_ReturnsNullForVisionLlm()
    {
        var image = new AttachmentItem { Kind = AttachmentKind.Image, DisplayName = "cap.png", ImagePngBytes = [1, 2, 3] };
        var resp = OfflineIntentMatcher.TryMatch(_config, "annoter mes schémas dans obsidian", [image]);
        Assert.Null(resp);
    }
}
