using FrogHub.Models;
using FrogHub.Services;
using Xunit;

namespace FrogHub.Tests;

public class AutonomyPolicyTests
{
    [Theory]
    [InlineData("launch_app", false)]
    [InlineData("launch_workspace", false)]
    [InlineData("start_pomodoro", false)]
    [InlineData("obsidian_quick_note", false)]
    [InlineData("run_powershell", true)]
    [InlineData("file_rename", true)]
    [InlineData("file_delete", true)]
    [InlineData("unknown_action", true)]
    public void RequiresConfirmation_AppliesBalancedRules(string actionType, bool expected)
    {
        Assert.Equal(expected, AutonomyPolicy.RequiresConfirmation(actionType));
    }

    [Fact]
    public void ApplyPolicy_SetsFlagOnResponseActions()
    {
        var resp = new AssistantResponse
        {
            Actions =
            [
                new ProposedAction { Type = "launch_workspace" },
                new ProposedAction { Type = "run_powershell" }
            ]
        };

        AutonomyPolicy.ApplyPolicy(resp);
        Assert.False(resp.Actions[0].RequiresConfirmation);
        Assert.True(resp.Actions[1].RequiresConfirmation);
    }
}
