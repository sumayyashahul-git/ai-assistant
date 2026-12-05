using AiAssistant.Api.Tickets;

namespace AiAssistant.Api.Tests;

public class TicketRulesTests
{
    [Theory]
    [InlineData("network", "Network")]
    [InlineData(" Hardware ", "Hardware")]
    [InlineData("accountaccess", "AccountAccess")]
    [InlineData("Printer stuff", "Other")]
    [InlineData(null, "Other")]
    public void Category_is_normalised_to_an_allowed_value(string? input, string expected) =>
        Assert.Equal(expected, TicketRules.NormalizeCategory(input));

    [Theory]
    [InlineData("high", "High")]
    [InlineData("urgent", "Medium")]
    public void Priority_is_normalised_to_an_allowed_value(string input, string expected) =>
        Assert.Equal(expected, TicketRules.NormalizePriority(input));

    [Theory]
    [InlineData("in progress", "InProgress")]
    [InlineData("RESOLVED", "Resolved")]
    [InlineData("", null)]
    [InlineData("deleted", null)]
    public void Status_is_normalised_or_rejected(string input, string? expected) =>
        Assert.Equal(expected, TicketRules.NormalizeStatus(input));
}
