using MySpace.Core.Api;
using MySpace.Core.Models;
using MySpace.Core.Sites;

namespace MySpace.Core.Search;

/// <summary>What one site answered for a search: its titles, or why it couldn't answer.</summary>
public sealed record SiteSearchResult(SiteInfo Site, IReadOnlyList<Title> Titles, bool IsStale, string? Error, bool HasMore);

/// <summary>Searches animee, cinemee and mangee at once. Each site answers (or fails) on its own.</summary>
public sealed class GlobalSearch(IReadOnlyList<SiteApiClient> clients)
{
    public async Task<IReadOnlyList<SiteSearchResult>> SearchAsync(string text, CancellationToken ct = default)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return [];
        var tasks = clients.Select(client => SearchOneAsync(client, text, ct)).ToArray();
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static async Task<SiteSearchResult> SearchOneAsync(SiteApiClient client, string text, CancellationToken ct)
    {
        try
        {
            var result = await client.SearchAsync(new SearchQuery { Text = text }, ct).ConfigureAwait(false);
            return new SiteSearchResult(client.Site, result.Value.Results, result.IsStale, null, result.Value.PageInfo?.HasNextPage ?? false);
        }
        catch (ApiException error)
        {
            return new SiteSearchResult(client.Site, [], false, error.Message, false);
        }
    }
}
