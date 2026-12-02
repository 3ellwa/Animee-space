using System.Text.Json;
using MySpace.Core.Api;
using MySpace.Core.Library;
using MySpace.Core.Sites;

namespace MySpace.Core.Account;

/// <summary>Where the session token is kept between runs (Windows Credential Manager in the app).</summary>
public interface ISessionTokenStore
{
    string? Load();
    void Save(string token);
    void Clear();
}

/// <summary>
/// The signed-in account for the whole app: sign in / out, restoring the session at start-up and
/// syncing the library on all three services. The library works the same signed out; signing in
/// uploads what this PC has and downloads the rest.
/// </summary>
public sealed class AccountService
{
    private static readonly TimeSpan PushDelay = TimeSpan.FromSeconds(20);
    private readonly AccountClient _client;
    private readonly ISessionTokenStore _tokens;
    private readonly LibraryStore _library;
    private readonly LibrarySync _sync;
    private readonly TimeProvider _time;
    private string? _token;
    private ITimer? _pushTimer;
    private readonly Lock _gate = new();
    private Task<IReadOnlyList<SyncResult>>? _pulling;

    public AccountService(AccountClient client, ISessionTokenStore tokens, LibraryStore library, TimeProvider? time = null)
    {
        _client = client;
        _tokens = tokens;
        _library = library;
        _time = time ?? TimeProvider.System;
        _sync = new LibrarySync(library, client);
        _sync.SessionExpired += OnSessionExpired;
        _sync.PrefsReceived += prefs => Prefs = prefs;
        _library.Changed += _ => SchedulePush();
    }

    public AccountUser? User { get; private set; }
    public bool IsSignedIn => User is not null;
    /// <summary>Signed in, but the server could not be reached to confirm it (offline start).</summary>
    public bool IsOffline { get; private set; }
    public DateTimeOffset? LastSynced { get; private set; }
    public string? LastSyncError { get; private set; }
    /// <summary>Playback settings saved with the account (1 autoplay, 2 autoskip, 4 prefer dub, 8 prefer AnimeParadise).</summary>
    public int? Prefs { get; private set; }

    /// <summary>Sign-in state or sync status changed.</summary>
    public event Action? StateChanged;

    /// <summary>The account ended the session (expired, or "sign out everywhere" on another device).</summary>
    public event Action? SessionExpired;

    /// <summary>Called once at start-up: picks the saved session up again, then syncs in the background.</summary>
    public async Task RestoreAsync(CancellationToken ct = default)
    {
        var token = _tokens.Load();
        if (token is null) return;
        try
        {
            var user = await _client.GetUserAsync(token, ct).ConfigureAwait(false);
            if (user is null) { _tokens.Clear(); await ForgetUserAsync().ConfigureAwait(false); Raise(); return; }
            _token = token;
            User = user;
            IsOffline = false;
            await RememberUserAsync(user).ConfigureAwait(false);
        }
        catch (ApiException error) when (error.IsNetworkFailure || (int?)error.Status >= 500)
        {
            // Offline start: stay signed in with the name we knew; sync once the server answers.
            var saved = await _library.GetValueAsync("account.user", ct).ConfigureAwait(false);
            if (saved is null) return;
            _token = token;
            User = JsonSerializer.Deserialize(saved, AccountUserJson.Default.AccountUser);
            IsOffline = User is not null;
            LastSyncError = error.Message;
        }
        Raise();
        if (User is not null) _ = SyncAllAsync(CancellationToken.None);
    }

    public Task SignInAsync(string username, string password, CancellationToken ct = default)
        => StartAsync(_client.SignInAsync(username, password, ct), ct);

    public Task RegisterAsync(string username, string password, CancellationToken ct = default)
        => StartAsync(_client.RegisterAsync(username, password, ct), ct);

    private async Task StartAsync(Task<AccountSession> signing, CancellationToken ct)
    {
        var session = await signing.ConfigureAwait(false);
        _tokens.Save(session.Token);
        _token = session.Token;
        User = session.User;
        IsOffline = false;
        await RememberUserAsync(session.User).ConfigureAwait(false);
        Raise();
        await SyncAllAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Signs out on this PC (or on every device). Waiting changes are uploaded first. Returns how
    /// many changes could not be uploaded and stay only on this PC (0 unless offline).
    /// </summary>
    public async Task<int> SignOutAsync(bool everywhere, bool removeFromThisPc, CancellationToken ct = default)
    {
        var token = _token;
        var unsynced = 0;
        if (token is not null)
        {
            foreach (var site in Enum.GetValues<Site>())
            {
                var result = await _sync.PushAsync(site, token, ct).ConfigureAwait(false);
                if (!result.Ok) unsynced += await _library.DirtyCountAsync(site, ct).ConfigureAwait(false);
            }
            try { await _client.SignOutAsync(token, everywhere, ct).ConfigureAwait(false); }
            catch (ApiException) when (!everywhere)
            {
                // Signing out on this PC only needs the token gone, which happens below.
            }
        }
        _pushTimer?.Dispose();
        _pushTimer = null;
        _tokens.Clear();
        _token = null;
        User = null;
        IsOffline = false;
        LastSynced = null;
        LastSyncError = null;
        await ForgetUserAsync().ConfigureAwait(false);
        if (removeFromThisPc) await _library.ClearAsync(ct).ConfigureAwait(false);
        Raise();
        return removeFromThisPc ? 0 : unsynced;
    }

    /// <summary>Full download and merge on all three services; concurrent callers share one run.</summary>
    public Task<IReadOnlyList<SyncResult>> SyncAllAsync(CancellationToken ct = default)
    {
        var token = _token;
        if (token is null) return Task.FromResult<IReadOnlyList<SyncResult>>([]);
        lock (_gate)
        {
            if (_pulling is { IsCompleted: false }) return _pulling;
            return _pulling = RunPullAsync(token, ct);
        }
    }

    /// <summary>Pulls again if the last sync is older than <paramref name="maxAge"/> (window shown again, etc.).</summary>
    public Task FreshenAsync(TimeSpan maxAge)
    {
        if (_token is null) return Task.CompletedTask;
        if (LastSynced is { } last && _time.GetUtcNow() - last < maxAge && LastSyncError is null) return Task.CompletedTask;
        return SyncAllAsync();
    }

    /// <summary>Uploads waiting changes now instead of after the short delay (player closed, app closing).</summary>
    public async Task FlushAsync(CancellationToken ct = default)
    {
        var token = _token;
        if (token is null) return;
        _pushTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        var results = await Task.WhenAll(Enum.GetValues<Site>().Select(s => _sync.PushAsync(s, token, ct))).ConfigureAwait(false);
        Record(results);
    }

    private async Task<IReadOnlyList<SyncResult>> RunPullAsync(string token, CancellationToken ct)
    {
        var results = await Task.WhenAll(Enum.GetValues<Site>().Select(s => _sync.PullAsync(s, token, ct))).ConfigureAwait(false);
        if (results.Any(r => r.Ok)) IsOffline = false;
        Record(results);
        return results;
    }

    private void Record(IReadOnlyList<SyncResult> results)
    {
        if (User is null) return; // signed out meanwhile
        var failed = results.FirstOrDefault(r => !r.Ok);
        LastSyncError = failed is null ? null : $"{SiteInfo.Of(failed.Site).Label}: {failed.Error}";
        if (results.Any(r => r.Ok)) LastSynced = _time.GetUtcNow();
        Raise();
    }

    private void SchedulePush()
    {
        if (_token is null) return;
        if (_pushTimer is null) _pushTimer = _time.CreateTimer(_ => _ = FlushAsync(), null, PushDelay, Timeout.InfiniteTimeSpan);
        else _pushTimer.Change(PushDelay, Timeout.InfiniteTimeSpan);
    }

    private void OnSessionExpired()
    {
        if (_token is null) return;
        _tokens.Clear();
        _token = null;
        User = null;
        IsOffline = false;
        LastSyncError = "Your session ended. Sign in again to keep syncing.";
        _ = ForgetUserAsync();
        Raise();
        SessionExpired?.Invoke();
    }

    private Task RememberUserAsync(AccountUser user)
        => _library.SetValueAsync("account.user", JsonSerializer.Serialize(user, AccountUserJson.Default.AccountUser));

    private Task ForgetUserAsync() => _library.SetValueAsync("account.user", null);

    private void Raise() => StateChanged?.Invoke();
}

[System.Text.Json.Serialization.JsonSerializable(typeof(AccountUser))]
internal sealed partial class AccountUserJson : System.Text.Json.Serialization.JsonSerializerContext;
