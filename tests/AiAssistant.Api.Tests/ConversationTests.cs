using AiAssistant.Api.Chat;
using Microsoft.Extensions.AI;

namespace AiAssistant.Api.Tests;

public class ConversationTests
{
    private const string SystemPrompt = "You are a test assistant.";

    private static Conversation Create(int maxHistory = 4) => new(Guid.NewGuid(), "ravi", SystemPrompt, maxHistory);

    private static ChatMessage User(string text) => new(ChatRole.User, text);
    private static ChatMessage Assistant(string text) => new(ChatRole.Assistant, text);

    [Fact]
    public void BuildPrompt_puts_system_first_and_new_user_message_last()
    {
        var conversation = Create();
        conversation.Commit(User("u1"), [Assistant("a1")]);

        var prompt = conversation.BuildPrompt(User("u2"));

        Assert.Equal(ChatRole.System, prompt[0].Role);
        Assert.Equal(SystemPrompt, prompt[0].Text);
        Assert.Equal(new[] { "u1", "a1", "u2" }, prompt.Skip(1).Select(m => m.Text));
    }

    [Fact]
    public void BuildPrompt_does_not_store_the_message_until_commit()
    {
        var conversation = Create();

        _ = conversation.BuildPrompt(User("this call failed"));

        Assert.Empty(conversation.GetHistory());
    }

    [Fact]
    public void Commit_drops_oldest_messages_beyond_the_limit()
    {
        var conversation = Create(maxHistory: 4);

        conversation.Commit(User("u1"), [Assistant("a1")]);
        conversation.Commit(User("u2"), [Assistant("a2")]);
        conversation.Commit(User("u3"), [Assistant("a3")]);

        Assert.Equal(new[] { "u2", "a2", "u3", "a3" }, conversation.GetHistory().Select(m => m.Text));
    }

    [Fact]
    public void Commit_never_leaves_history_starting_on_an_assistant_message()
    {
        var conversation = Create(maxHistory: 3);

        conversation.Commit(User("u1"), [Assistant("a1")]);
        conversation.Commit(User("u2"), [Assistant("a2")]);

        var history = conversation.GetHistory();
        Assert.Equal(ChatRole.User, history[0].Role);
        Assert.Equal(new[] { "u2", "a2" }, history.Select(m => m.Text));
    }
}
