using System.Net;
using MySpace.Core.Account;
using MySpace.Core.Api;
using MySpace.Core.Sites;

namespace MySpace.Core.Library;

/// <summary>The outcome of syncing one service.</summary>
public sealed record SyncResult(Site Site, bool Ok, int Changed, string? Error);

/// <summary>
/// Keeps the local library and the account in step, one service at a time, with the website's
/// rules (functions/_lib/account.js): newest change wins for list and progress, watched episodes
/// are combined, at most 200 rows per upload. A 401 means the session ended.
/// </summary>
public sealed class LibrarySync(LibraryStore store, AccountClient account)
{
    public const int MaxRowsPerPush = 200;
    private const int MaxPushRounds = 30; // 6,000 rows: more than any library may hold (5,000)
    private readonly SemaphoreSlim[] _locks = Enum.GetValues<Site>().Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    /// <summary>The token was refused: the user has to sign in again.</summary>
    public event Action? SessionExpired;

    /// <summary>The account's playback settings (low 4 bits), as last seen on the server.</summary>
    public event Action<int>? PrefsReceived;

    /// <summary>Downloads the whole library, merges it, then uploads what only this PC has.</summary>
    public async Task<SyncResult> PullAsync(Site site, string token, CancellationToken ct = default)
    {
        await _locks[(int)site].WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var data = await account.GetLibraryAsync(site, token, ct).ConfigureAwait(false);
            await store.LearnClockAsync(data.Now, ct).ConfigureAwait(false);
            var changed = await store.MergeDownloadAsync(site, data.Rows, ct).ConfigureAwait(false);
            PrefsReceived?.Invoke(data.Prefs & 15);
            changed += await PushLockedAsync(site, token, ct).ConfigureAwait(false);
            return new SyncResult(site, true, changed, null);
        }
        catch (ApiException error) { return Failed(site, error); }
        finally { _locks[(int)site].Release(); }
    }

    /// <summary>Uploads local changes (if any).</summary>
    public async Task<SyncResult> PushAsync(Site site, string token, CancellationToken ct = default)
    {
        await _locks[(int)site].WaitAsync(ct).ConfigureAwait(false);
        try { return new SyncResult(site, true, await PushLockedAsync(site, token, ct).ConfigureAwait(false), null); }
        catch (ApiException error) { return Failed(site, error); }
        finally { _locks[(int)site].Release(); }
    }

    private async Task<int> PushLockedAsync(Site site, string token, CancellationToken ct)
    {
        var changed = 0;
        for (var round = 0; round < MaxPushRounds; round++)
        {
            var pending = await store.PendingAsync(site, MaxRowsPerPush, ct).ConfigureAwait(false);
            if (pending.Count == 0) break;
            var reply = await account.SyncAsync(site, token, pending.Select(p => p.Row).ToList(), null, ct).ConfigureAwait(false);
            await store.LearnClockAsync(reply.Now, ct).ConfigureAwait(false);
            changed += await store.CompleteUploadAsync(site, pending, reply.Rows, ct).ConfigureAwait(false);
            // A short batch was everything; rows edited during the request wait for the next push.
            if (pending.Count < MaxRowsPerPush) break;
        }
        return changed;
    }

    private SyncResult Failed(Site site, ApiException error)
    {
        if (error.Status == HttpStatusCode.Unauthorized) SessionExpired?.Invoke();
        return new SyncResult(site, false, 0, error.Message);
    }
}
