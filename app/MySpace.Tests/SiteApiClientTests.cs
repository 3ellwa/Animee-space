using System.Net;
using MySpace.Core.Api;
using MySpace.Core.Data;
using MySpace.Core.Search;
using MySpace.Core.Sites;

namespace MySpace.Tests;

public sealed class SiteApiClientTests : IAsyncLifetime
{
    private const string PopularBody = """
        {"name":"popular","results":[{"id":"16498","title":"Attack on Titan","cover":"https://cdn.myanimelist.net/a.webp","format":"TV","year":2013,"episodes":25,"score":85.8,"genres":["Action"]}]}
        """;

    private AppDatabase _db = null!;
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));

    public async Task InitializeAsync() => _db = await AppDatabase.OpenInMemoryAsync();
    public async Task DisposeAsync() => await _db.DisposeAsync();

    private (SiteApiClient Client, FakeHandler Handler) Make(SiteInfo site, Func<HttpRequestMessage, int, HttpResponseMessage> answer)
    {
        var handler = new FakeHandler(answer);
        var client = new SiteApiClient(site, new HttpClient(handler), new ResponseCache(_db, _clock), _ => TimeSpan.Zero);
        return (client, handler);
    }

    [Fact]
    public async Task Reads_a_list_and_marks_the_site()
    {
        var (client, handler) = Make(SiteInfo.Animee, (_, _) => FakeHandler.Json(PopularBody));
        var result = await client.GetListAsync("popular", 3);

        var title = Assert.Single(result.Value.Results);
        Assert.Equal("Attack on Titan", title.DisplayName);
        Assert.Equal(Site.Animee, title.Site);
        Assert.Equal("TV · 2013 · 25 episodes", title.Subtitle);
        Assert.Equal("8.6", title.ScoreText);
        Assert.False(result.IsStale);
        Assert.Equal("https://animee.space/api/list/popular?limit=3", handler.Requests.Single().ToString());
    }

    [Fact]
    public async Task A_fresh_saved_copy_skips_the_network()
    {
        var (client, handler) = Make(SiteInfo.Animee, (_, _) => FakeHandler.Json(PopularBody));
        await client.GetListAsync("popular");
        _clock.Advance(TimeSpan.FromMinutes(10));
        await client.GetListAsync("popular");
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Offline_falls_back_to_the_saved_copy_marked_stale()
    {
        var online = true;
        var (client, _) = Make(SiteInfo.Animee, (_, _) => online ? FakeHandler.Json(PopularBody) : FakeHandler.Offline());
        await client.GetListAsync("popular");
        _clock.Advance(TimeSpan.FromHours(5));
        online = false;

        var result = await client.GetListAsync("popular");
        Assert.True(result.IsStale);
        Assert.Equal("Attack on Titan", result.Value.Results[0].Name);
    }

    [Fact]
    public async Task Offline_with_nothing_saved_is_a_clear_network_error_after_limited_retries()
    {
        var (client, handler) = Make(SiteInfo.Cinemee, (_, _) => FakeHandler.Offline());
        var error = await Assert.ThrowsAsync<ApiException>(() => client.GetListAsync("popular"));
        Assert.True(error.IsNetworkFailure);
        Assert.Contains("cinemee", error.Message);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Server_errors_are_retried_then_succeed()
    {
        var (client, handler) = Make(SiteInfo.Animee, (_, n) => n < 3
            ? FakeHandler.Json("""{"error":"busy"}""", HttpStatusCode.ServiceUnavailable)
            : FakeHandler.Json(PopularBody));
        var result = await client.GetListAsync("popular");
        Assert.Single(result.Value.Results);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Client_errors_are_not_retried_and_carry_the_server_message()
    {
        var (client, handler) = Make(SiteInfo.Animee, (_, _) => FakeHandler.Json("""{"error":"Not found"}""", HttpStatusCode.NotFound));
        var error = await Assert.ThrowsAsync<ApiException>(() => client.GetTitleAsync("123"));
        Assert.Equal(HttpStatusCode.NotFound, error.Status);
        Assert.Equal("Not found", error.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Bad_ids_never_reach_the_network()
    {
        var (client, handler) = Make(SiteInfo.Animee, (_, _) => FakeHandler.Json("{}"));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetTitleAsync("../admin"));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Mangee_proxy_paths_become_absolute_and_unsafe_addresses_are_dropped()
    {
        const string body = """
            {"results":[{"id":"1","mediaType":"manga","title":"X","cover":"/api/mdimg?u=https%3A%2F%2Fuploads.mangadex.org%2Fcovers%2Fa.jpg","banner":"javascript:alert(1)"}]}
            """;
        var (client, _) = Make(SiteInfo.Mangee, (_, _) => FakeHandler.Json(body));
        var title = (await client.GetListAsync("airing")).Value.Results[0];
        Assert.StartsWith("https://mangee.animee.space/api/mdimg?u=", title.Cover);
        Assert.Null(title.Banner);
        Assert.Null(client.Absolute("http://insecure.example/a.jpg"));
    }

    [Fact]
    public void MyAnimeList_webp_covers_become_the_jpeg_next_to_them()
    {
        var (client, _) = Make(SiteInfo.Animee, (_, _) => FakeHandler.Json("{}"));
        Assert.Equal("https://cdn.myanimelist.net/images/anime/1626/148097l.jpg", client.Absolute("https://cdn.myanimelist.net/images/anime/1626/148097l.webp"));
        Assert.Equal("https://s4.anilist.co/file/a.webp", client.Absolute("https://s4.anilist.co/file/a.webp"));
        Assert.Equal("https://cdn.myanimelist.net/images/anime/1/1l.jpg", client.Absolute("https://cdn.myanimelist.net/images/anime/1/1l.jpg"));
    }

    [Fact]
    public async Task Unreadable_answers_are_an_error_not_an_empty_list()
    {
        var (client, _) = Make(SiteInfo.Animee, (_, _) => FakeHandler.Json("<html>challenge</html>"));
        await Assert.ThrowsAsync<ApiException>(() => client.GetListAsync("popular"));
    }

    [Fact]
    public void Search_query_only_sends_what_was_set()
    {
        Assert.Equal("q=one%20piece&page=2&order=score&letter=B",
            new SearchQuery { Text = " one piece ", Page = 2, Order = "score", Letter = 'b' }.ToQueryString());
        Assert.Equal("", new SearchQuery { Letter = '#' }.ToQueryString());
    }

    [Fact]
    public async Task Global_search_keeps_the_other_sites_when_one_fails()
    {
        var (anime, _) = Make(SiteInfo.Animee, (_, _) => FakeHandler.Json(PopularBody));
        var (cinema, _) = Make(SiteInfo.Cinemee, (_, _) => FakeHandler.Offline());
        var (manga, _) = Make(SiteInfo.Mangee, (_, _) => FakeHandler.Json("""{"results":[]}"""));

        var results = await new GlobalSearch([anime, cinema, manga]).SearchAsync("titan");
        Assert.Single(results[0].Titles);
        Assert.NotNull(results[1].Error);
        Assert.Empty(results[2].Titles);
        Assert.Null(results[2].Error);
    }

    [Fact]
    public async Task Prune_removes_only_old_copies()
    {
        var cache = new ResponseCache(_db, _clock);
        await cache.PutAsync("old", "{}");
        _clock.Advance(TimeSpan.FromDays(31));
        await cache.PutAsync("new", "{}");
        Assert.Equal(1, await cache.PruneAsync());
        Assert.NotNull(await cache.GetAsync("new"));
        Assert.Null(await cache.GetAsync("old"));
    }
}

public sealed class TitleJsonTests
{
    [Fact]
    public void FractionalChapterCountsKeepTheWholePart()
    {
        // mangee lists send the latest chapter number, which can have a fraction.
        var list = System.Text.Json.JsonSerializer.Deserialize(
            """{"results":[{"id":"65","episodes":200.3,"availableEpisodes":"12"},{"id":"66","episodes":null}]}""",
            MySpace.Core.Models.ApiJson.Default.TitleList)!;
        Assert.Equal(200, list.Results[0].Episodes);
        Assert.Equal(12, list.Results[0].AvailableEpisodes);
        Assert.Null(list.Results[1].Episodes);
    }
}
