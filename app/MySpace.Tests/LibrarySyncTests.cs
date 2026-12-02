using MySpace.Core.Account;
using MySpace.Core.Data;
using MySpace.Core.Library;
using MySpace.Core.Sites;

namespace MySpace.Tests;

public sealed class WatchedTests
{
    [Fact]
    public void Encodes_like_the_website()
    {
        // Episodes 1, 2 and 9: byte 0 = 0b11, byte 1 = 0b1 → base64 of [3, 1].
        Assert.Equal(Convert.ToBase64String([3, 1]), Watched.Encode([1, 2, 9]));
        Assert.Null(Watched.Encode([]));
        Assert.Null(Watched.Encode([0, -4]));
    }

    [Fact]
    public void Round_trips_and_ignores_garbage()
    {
        int[] episodes = [1, 7, 8, 64, 500, 1100];
        Assert.Equal(episodes, Watched.Decode(Watched.Encode(episodes)));
        Assert.Empty(Watched.Decode("not base64!"));
        Assert.Empty(Watched.Decode(null));
    }
}

public sealed class LibraryEntryTests
{
    [Fact]
    public void Packs_status_flags_and_rating_into_one_number()
    {
        var e = new LibraryEntry { Status = ListStatus.OnHold, IsFavourite = true, Rating = 9, Language = "dub", IsFollowing = true };
        Assert.Equal(4 | 8 | 16 | 32 | 64 | (9 << 7), e.S);
        e.Status = ListStatus.Completed;
        e.Language = "sub";
        e.Rating = 0;
        Assert.Equal(3 | 8 | 16 | 64, e.S);
        Assert.Equal("sub", e.Language);
        Assert.True(e.IsOnList);
        Assert.False(new LibraryEntry { Status = ListStatus.NotInterested }.IsOnList);
    }
}

public sealed class LibrarySyncTests : IAsyncLifetime
{
    private AppDatabase _db = null!;
    private LibraryStore _store = null!;
    private readonly FakeAccountServer _server = new();
    private readonly FakeClock _clock = new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
    private AccountClient _client = null!;
    private LibrarySync _sync = null!;
    private const string Animee = "animee.space";

    public async Task InitializeAsync()
    {
        _db = await AppDatabase.OpenInMemoryAsync();
        _store = new LibraryStore(_db, _clock);
        _client = new AccountClient(new HttpClient(_server));
        _sync = new LibrarySync(_store, _client);
    }

    public async Task DisposeAsync() => await _db.DisposeAsync();

    [Fact]
    public async Task Sign_in_returns_the_session_token_and_a_wrong_password_is_refused()
    {
        var session = await _client.SignInAsync("Tester ", "correct horse");
        Assert.Equal("tester", session.User.Name);
        Assert.Equal(FakeAccountServer.Token, session.Token);

        var error = await Assert.ThrowsAsync<MySpace.Core.Api.ApiException>(() => _client.SignInAsync("tester", "wrong"));
        Assert.Equal("Wrong username or password", error.Message);
    }

    [Fact]
    public async Task Pull_downloads_the_account_and_uploads_what_only_this_pc_has()
    {
        _server.Library(Animee)["21"] = FakeAccountServer.Row("21", s: 1, ep: 5, u: 1_799_000_000, w: Watched.Encode([1, 2, 3, 4]));
        await _store.UpdateAsync(Site.Animee, "5114", e => e.Status = ListStatus.Planning);

        var result = await _sync.PullAsync(Site.Animee, FakeAccountServer.Token);

        Assert.True(result.Ok, result.Error);
        var onePiece = await _store.GetAsync(Site.Animee, "21");
        Assert.Equal(ListStatus.Watching, onePiece!.Status);
        Assert.Equal([1, 2, 3, 4], onePiece.WatchedEpisodes);
        Assert.True(_server.Library(Animee).ContainsKey("5114"));
        Assert.Equal(0, await _store.DirtyCountAsync(Site.Animee));
    }

    [Fact]
    public async Task Newest_change_wins_and_watched_episodes_are_combined()
    {
        // This PC finished episode 3 later than the server's record; the server has episode 1 and 2 from a phone.
        _server.Library(Animee)["1"] = FakeAccountServer.Row("1", s: 2, ep: 2, u: 1_799_999_000, w: Watched.Encode([1, 2]));
        await _store.UpdateAsync(Site.Animee, "1", e => { e.Status = ListStatus.Watching; e.Episode = 3; e.WatchedEpisodes.Add(3); });

        await _sync.PullAsync(Site.Animee, FakeAccountServer.Token);

        var local = await _store.GetAsync(Site.Animee, "1");
        Assert.Equal(ListStatus.Watching, local!.Status);
        Assert.Equal(3, local.Episode);
        Assert.Equal([1, 2, 3], local.WatchedEpisodes);
        var server = _server.Library(Animee)["1"];
        Assert.Equal(1, (int)server["s"]!);
        Assert.Equal([1, 2, 3], Watched.Decode((string?)server["w"]));
    }

    [Fact]
    public async Task An_older_local_change_gives_way_to_the_server()
    {
        await _store.UpdateAsync(Site.Animee, "1", e => e.Status = ListStatus.Planning);
        _server.Library(Animee)["1"] = FakeAccountServer.Row("1", s: 3, ep: 12, u: 1_800_000_500);

        await _sync.PullAsync(Site.Animee, FakeAccountServer.Token);

        Assert.Equal(ListStatus.Completed, (await _store.GetAsync(Site.Animee, "1"))!.Status);
    }

    [Fact]
    public async Task Removing_a_title_deletes_it_on_the_server_and_here()
    {
        _server.Library(Animee)["9"] = FakeAccountServer.Row("9", s: 1, ep: 1, u: 1_799_000_000);
        await _sync.PullAsync(Site.Animee, FakeAccountServer.Token);

        await _store.RemoveAsync(Site.Animee, "9");
        await _sync.PushAsync(Site.Animee, FakeAccountServer.Token);

        Assert.False(_server.Library(Animee).ContainsKey("9"));
        Assert.Null(await _store.GetAsync(Site.Animee, "9"));
    }

    [Fact]
    public async Task A_change_made_while_uploading_is_kept_and_sent_next_time()
    {
        await _store.UpdateAsync(Site.Animee, "7", e => { e.Status = ListStatus.Watching; e.Episode = 1; });
        _server.DuringSync = async () =>
        {
            _server.DuringSync = null;
            _clock.Advance(TimeSpan.FromSeconds(1));
            await _store.UpdateAsync(Site.Animee, "7", e => e.Episode = 2);
        };

        await _sync.PushAsync(Site.Animee, FakeAccountServer.Token);
        Assert.Equal(2, (await _store.GetAsync(Site.Animee, "7"))!.Episode);
        Assert.Equal(1, await _store.DirtyCountAsync(Site.Animee));

        await _sync.PushAsync(Site.Animee, FakeAccountServer.Token);
        Assert.Equal(2, (int)_server.Library(Animee)["7"]["ep"]!);
        Assert.Equal(0, await _store.DirtyCountAsync(Site.Animee));
    }

    [Fact]
    public async Task Uploads_in_batches_of_200()
    {
        for (var i = 1; i <= 450; i++) await _store.UpdateAsync(Site.Mangee, i.ToString(), e => e.Status = ListStatus.Planning);

        var result = await _sync.PushAsync(Site.Mangee, FakeAccountServer.Token);

        Assert.True(result.Ok, result.Error);
        Assert.Equal(450, _server.Library("mangee.animee.space").Count);
        Assert.Equal(3, _server.Calls.Count(c => c.EndsWith("/api/me/sync")));
    }

    [Fact]
    public async Task The_server_clock_stamps_local_changes()
    {
        _server.Now = 1_800_003_600; // the PC clock is an hour behind
        await _sync.PullAsync(Site.Animee, FakeAccountServer.Token);

        var entry = await _store.UpdateAsync(Site.Animee, "3", e => e.IsFavourite = true);

        Assert.Equal(1_800_003_600, entry.Updated);
    }

    [Fact]
    public async Task Sites_are_kept_apart()
    {
        await _store.UpdateAsync(Site.Cinemee, "1396", e => e.Status = ListStatus.Watching);
        await _sync.PullAsync(Site.Animee, FakeAccountServer.Token);
        await _sync.PullAsync(Site.Cinemee, FakeAccountServer.Token);

        Assert.Empty(_server.Library(Animee));
        Assert.True(_server.Library("cinemee.animee.space").ContainsKey("1396"));
    }

    [Fact]
    public async Task An_expired_session_is_reported_and_nothing_is_lost()
    {
        var expired = false;
        _sync.SessionExpired += () => expired = true;
        await _store.UpdateAsync(Site.Animee, "1", e => e.Status = ListStatus.Watching);
        _server.Expired = true;

        var result = await _sync.PushAsync(Site.Animee, FakeAccountServer.Token);

        Assert.False(result.Ok);
        Assert.True(expired);
        Assert.Equal(1, await _store.DirtyCountAsync(Site.Animee));
    }

    [Fact]
    public async Task Account_service_signs_in_syncs_and_signs_out()
    {
        var tokens = new MemoryTokenStore();
        var account = new AccountService(_client, tokens, _store, _clock);
        _server.Library("mangee.animee.space")["44"] = FakeAccountServer.Row("44", s: 1, ep: 30, u: 1_799_000_000);

        await account.SignInAsync("tester", "correct horse");

        Assert.Equal("tester", account.User!.Name);
        Assert.Equal(FakeAccountServer.Token, tokens.Token);
        Assert.Equal(5, account.Prefs);
        Assert.Null(account.LastSyncError);
        Assert.NotNull(await _store.GetAsync(Site.Mangee, "44"));

        // A new run picks the saved session up again.
        var again = new AccountService(_client, tokens, _store, _clock);
        await again.RestoreAsync();
        Assert.Equal("tester", again.User!.Name);

        await again.SignOutAsync(everywhere: false, removeFromThisPc: true);
        Assert.Null(tokens.Token);
        Assert.False(again.IsSignedIn);
        Assert.Empty(await _store.AllAsync());
    }

    [Fact]
    public async Task Starting_offline_keeps_you_signed_in()
    {
        var tokens = new MemoryTokenStore();
        await new AccountService(_client, tokens, _store, _clock).SignInAsync("tester", "correct horse");
        _server.Offline = true;

        var account = new AccountService(_client, tokens, _store, _clock);
        await account.RestoreAsync();

        Assert.True(account.IsSignedIn);
        Assert.True(account.IsOffline);
        Assert.Equal(FakeAccountServer.Token, tokens.Token);
    }

    [Fact]
    public async Task A_session_ended_elsewhere_signs_out_at_start()
    {
        var tokens = new MemoryTokenStore { Token = FakeAccountServer.Token };
        _server.Expired = true;

        var account = new AccountService(_client, tokens, _store, _clock);
        await account.RestoreAsync();

        Assert.False(account.IsSignedIn);
        Assert.Null(tokens.Token);
    }
}
