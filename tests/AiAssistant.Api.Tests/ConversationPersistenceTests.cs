using AiAssistant.Api.Chat;
using Microsoft.Extensions.AI;

namespace AiAssistant.Api.Tests;

/// <summary>
/// Conversations are saved as JSON and reloaded on the next request. If tool calls didn't survive
/// the round trip, the model would "forget" what it looked up after a restart.
/// </summary>
public class ConversationPersistenceTests
{
    [Fact]
    public void Text_message_survives_the_round_trip()
    {
        var original = new ChatMessage(ChatRole.User, "What is the status of ticket 1004?");

        var restored = ConversationSerializer.Deserialize(ConversationSerializer.Serialize(original));

        Assert.Equal(ChatRole.User, restored.Role);
        Assert.Equal(original.Text, restored.Text);
    }

    [Fact]
    public void Tool_call_and_tool_result_survive_the_round_trip()
    {
        var call = new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent("call-1", "get_ticket", new Dictionary<string, object?> { ["ticketId"] = 1004 })]);
        var result = new ChatMessage(ChatRole.Tool,
            [new FunctionResultContent("call-1", "Ticket 1004: Invoice approval screen shows error 500")]);

        var restoredCall = ConversationSerializer.Deserialize(ConversationSerializer.Serialize(call));
        var restoredResult = ConversationSerializer.Deserialize(ConversationSerializer.Serialize(result));

        var callContent = Assert.IsType<FunctionCallContent>(Assert.Single(restoredCall.Contents));
        Assert.Equal("get_ticket", callContent.Name);
        Assert.Equal("call-1", callContent.CallId);
        Assert.True(callContent.Arguments!.ContainsKey("ticketId"));

        var resultContent = Assert.IsType<FunctionResultContent>(Assert.Single(restoredResult.Contents));
        Assert.Equal("call-1", resultContent.CallId);
        Assert.Contains("1004", resultContent.Result?.ToString());
    }

    [Fact]
    public void Restored_history_is_trimmed_to_the_window()
    {
        var conversation = new Conversation(Guid.NewGuid(), "ravi", "System prompt.", maxHistoryMessages: 4);
        var saved = Enumerable.Range(1, 3).SelectMany(i => new[]
        {
            new ChatMessage(ChatRole.User, $"u{i}"),
            new ChatMessage(ChatRole.Assistant, $"a{i}")
        });

        conversation.Restore(saved);

        Assert.Equal(new[] { "u2", "a2", "u3", "a3" }, conversation.GetHistory().Select(m => m.Text));
    }
}
