using FrogHub.Services;
using Xunit;

namespace FrogHub.Tests;

public class AssistantResponseParserTests
{
    [Fact]
    public void Parse_FencedJson_ExtractsActionsAndEscalation()
    {
        const string raw = """
```json
{
  "reply": "Je passe en mode Dev.",
  "escalate_to_antigravity": false,
  "actions": [
    { "type": "launch_workspace", "summary": "Mode DEV", "args": { "workspace": "DEV" } }
  ]
}
```
""";

        var parsed = AssistantResponseParser.Parse(raw);
        Assert.Equal("Je passe en mode Dev.", parsed.Reply);
        Assert.Single(parsed.Actions);
        Assert.Equal("launch_workspace", parsed.Actions[0].Type);
        Assert.Equal("DEV", parsed.Actions[0].Args["workspace"]);
    }

    [Fact]
    public void Parse_ReasoningBlocksStrippedCleanly()
    {
        const string raw = "<think>reflexion</think>{\"reply\":\"Prêt.\",\"escalate_to_antigravity\":false,\"actions\":[]}";
        var parsed = AssistantResponseParser.Parse(raw);
        Assert.Equal("Prêt.", parsed.Reply);
    }
}
