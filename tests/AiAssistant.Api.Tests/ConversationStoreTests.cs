using AiAssistant.Api.Chat;
using AiAssistant.Api.Configuration;
using Microsoft.Extensions.Options;

namespace AiAssistant.Api.Tests;

public class ConversationStoreTests
{
    private static ConversationStore CreateStore() =>
        new(Options.Create(new AssistantSettings { SystemPrompt = "Base prompt.", MaxHistoryMessages = 10 }));

    [Fact]
    public void Owner_can_continue_their_own_conversation()
    {
        var store = CreateStore();
        var first = store.GetOrCreate(null, "ravi", "User is Ravi.");

        var again = store.GetOrCreate(first.Id, "ravi", "User is Ravi.");

        Assert.Same(first, again);
    }

    [Fact]
    public void Another_user_cannot_read_or_continue_someone_elses_conversation()
    {
        var store = CreateStore();
        var ravis = store.GetOrCreate(null, "ravi", "User is Ravi.");

        Assert.False(store.TryGet(ravis.Id, "sara", out _));

        var sarasAttempt = store.GetOrCreate(ravis.Id, "sara", "User is Sara.");
        Assert.NotEqual(ravis.Id, sarasAttempt.Id);
        Assert.Equal("sara", sarasAttempt.Owner);
    }

    [Fact]
    public void Another_user_cannot_delete_someone_elses_conversation()
    {
        var store = CreateStore();
        var ravis = store.GetOrCreate(null, "ravi", "User is Ravi.");

        Assert.False(store.Remove(ravis.Id, "sara"));
        Assert.True(store.TryGet(ravis.Id, "ravi", out _));
    }

    [Fact]
    public void User_context_is_added_to_the_system_prompt()
    {
        var store = CreateStore();
        var conversation = store.GetOrCreate(null, "ravi", "The signed-in user is Ravi.");

        var system = conversation.BuildPrompt(new(Microsoft.Extensions.AI.ChatRole.User, "hi"))[0];

        Assert.Contains("Base prompt.", system.Text);
        Assert.Contains("The signed-in user is Ravi.", system.Text);
    }
}
