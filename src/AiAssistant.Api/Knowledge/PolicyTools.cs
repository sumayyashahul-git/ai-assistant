using System.ComponentModel;
using System.Text;
using Microsoft.Extensions.AI;

namespace AiAssistant.Api.Knowledge;

public sealed record PolicySource(int Number, int DocumentId, string Title, int Page, string Excerpt, float Score);

/// <summary>
/// RAG as a tool ("agentic RAG"): the model decides when a question needs the policies and calls
/// search_policies. The tool returns numbered excerpts; the model must answer from them and cite [1], [2].
///
/// The sources are also collected here (one instance per request) so the API can send them to the UI
/// as clickable citations — the user can check the answer against the real document.
/// </summary>
public sealed class PolicyTools(PolicySearch search)
{
    private readonly List<PolicySource> _sources = [];

    public IReadOnlyList<PolicySource> Sources => _sources;

    public AITool AsAITool() => AIFunctionFactory.Create(SearchPoliciesAsync, name: "search_policies");

    [Description(
        "Searches the company's IT policy documents. Use it for any question about rules or how to do something: " +
        "VPN, passwords, accounts, MFA, Wi-Fi, laptops, equipment, software, access requests, approval limits. " +
        "Returns numbered excerpts to answer from.")]
    private async Task<string> SearchPoliciesAsync(
        [Description("What to look for, in a few words, e.g. 'VPN keeps disconnecting'.")] string query,
        CancellationToken cancellationToken)
    {
        var hits = await search.SearchAsync(query, top: 4, cancellationToken);
        if (hits.Count == 0)
        {
            return "No policy text was found that this user is allowed to see. " +
                   "Tell the user you couldn't find this in the policies they have access to, and suggest raising a ticket.";
        }

        // Merge chunks from the same page into one source, so the user sees each page once.
        var pages = hits
            .GroupBy(hit => (hit.DocumentId, hit.Page))
            .Select(group => group.OrderByDescending(h => h.Score).First() with
            {
                Content = string.Join(" ... ", group.OrderBy(h => h.ChunkId).Select(h => h.Content))
            });

        var text = new StringBuilder(
            "Policy excerpts. Answer only from these and cite them like [1]. " +
            "Copy numbers, amounts, limits and ranges exactly as written, and say which role each limit applies to.\n\n");
        foreach (var hit in pages)
        {
            var number = AddSource(hit);
            text.AppendLine($"[{number}] {hit.Title}, page {hit.Page}:");
            text.AppendLine(hit.Content);
            text.AppendLine();
        }

        return text.ToString();
    }

    private int AddSource(PolicyHit hit)
    {
        var existing = _sources.FindIndex(s => s.DocumentId == hit.DocumentId && s.Page == hit.Page);
        if (existing >= 0)
        {
            return _sources[existing].Number;
        }

        var source = new PolicySource(_sources.Count + 1, hit.DocumentId, hit.Title, hit.Page, hit.Content, hit.Score);
        _sources.Add(source);
        return source.Number;
    }
}
