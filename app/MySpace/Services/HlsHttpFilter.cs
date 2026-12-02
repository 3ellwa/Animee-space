using System.Runtime.InteropServices.WindowsRuntime;
using MySpace.Core.Playback;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.Web.Http;
using Windows.Web.Http.Filters;
using HttpRequestMessage = Windows.Web.Http.HttpRequestMessage;
using HttpResponseMessage = Windows.Web.Http.HttpResponseMessage;
using HttpProgress = Windows.Web.Http.HttpProgress;
using HttpStringContent = Windows.Web.Http.HttpStringContent;

namespace MySpace.Services;

/// <summary>
/// The web client the player hands to Windows for one stream. It adds the host's headers, asks
/// again for playlists that came back as an error page, and, when the pieces are spread
/// over mirror hosts, moves to another mirror when one refuses this connection (some answer 403 or
/// never answer), then keeps using the one that worked.
/// </summary>
public sealed class HlsHttpFilter(IReadOnlyDictionary<string, string> headers) : IHttpFilter
{
    // Long enough for a whole ~1.5 MB piece on a 0.7 Mbps line, in case the answer is buffered.
    private static readonly TimeSpan TryTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan BadFor = TimeSpan.FromMinutes(3);

    private readonly HttpBaseProtocolFilter _inner = new() { AllowUI = false };
    private readonly Lock _gate = new();
    private readonly List<string> _mirrors = [];
    private readonly Dictionary<string, DateTime> _badUntil = new(StringComparer.OrdinalIgnoreCase);
    private string? _good;

    public IAsyncOperationWithProgress<HttpResponseMessage, HttpProgress> SendRequestAsync(HttpRequestMessage request)
        => AsyncInfo.Run<HttpResponseMessage, HttpProgress>((ct, _) => SendAsync(request, ct));

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        AddHeaders(request);
        if (IsPlaylist(request.RequestUri)) return await PlaylistAsync(request, ct);
        if (!IsMirror(request.RequestUri.Host)) return await _inner.SendRequestAsync(request).AsTask(ct);
        return await MirroredAsync(request, ct);
    }

    /// <summary>
    /// A playlist that comes back as something else (Cloudflare's "Attention Required" page, a 403)
    /// makes Windows give up on the whole stream with ManifestParseFailure, so it is asked for again
    /// a couple of times before Windows sees the answer.
    /// </summary>
    private async Task<HttpResponseMessage> PlaylistAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        string text;
        for (var attempt = 1; ; attempt++)
        {
            response = await _inner.SendRequestAsync(attempt == 1 ? request : Clone(request, request.RequestUri)).AsTask(ct);
            text = response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync().AsTask(ct) : "";
            if (text.StartsWith("#EXTM3U", StringComparison.Ordinal)) break;
            var shown = text.Length > 0 ? text[..Math.Min(80, text.Length)].ReplaceLineEndings(" ") : "(no body)";
            Log.Warn($"player: playlist {request.RequestUri.Host}{request.RequestUri.AbsolutePath} came back {(int)response.StatusCode}: {shown} (try {attempt})");
            if (attempt == 3) return response;
            response.Dispose();
            await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
        }
        var (fixedText, hosts) = HlsPlaylistFix.Rewrite(text, PreferredHost);
        // Pieces spread over more than one host are mirrors of each other.
        if (hosts.Count > 1)
            lock (_gate) foreach (var host in hosts) if (!_mirrors.Contains(host, StringComparer.OrdinalIgnoreCase)) _mirrors.Add(host);
        var type = response.Content.Headers.ContentType?.MediaType ?? "application/vnd.apple.mpegurl";
        response.Content = new HttpStringContent(fixedText, UnicodeEncoding.Utf8, type);
        return response;
    }

    private async Task<HttpResponseMessage> MirroredAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage? last = null;
        Exception? lastError = null;
        foreach (var host in Order(request.RequestUri.Host))
        {
            var known = string.Equals(host, Volatile.Read(ref _good), StringComparison.OrdinalIgnoreCase);
            var attempt = Clone(request, new UriBuilder(request.RequestUri) { Host = host }.Uri);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (!known) limit.CancelAfter(TryTimeout);
            try
            {
                var response = await _inner.SendRequestAsync(attempt).AsTask(limit.Token);
                if (response.IsSuccessStatusCode)
                {
                    if (!known) Log.Info($"player: pieces now come from {host}");
                    Volatile.Write(ref _good, host);
                    last?.Dispose();
                    return response;
                }
                MarkBad(host);
                last?.Dispose();
                last = response;
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                MarkBad(host);
                lastError = error;
            }
        }
        if (last is not null) return last;
        throw lastError ?? new InvalidOperationException("no mirror answered");
    }

    /// <summary>The working mirror first, then the ones not known to fail, the failing ones last.</summary>
    private List<string> Order(string asked)
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            var all = _mirrors.Contains(asked, StringComparer.OrdinalIgnoreCase) ? [.. _mirrors] : new List<string>(_mirrors) { asked };
            return [.. all.OrderBy(h => string.Equals(h, _good, StringComparison.OrdinalIgnoreCase) ? 0
                    : _badUntil.TryGetValue(h, out var until) && until > now ? 2 : 1)
                .ThenBy(h => string.Equals(h, asked, StringComparison.OrdinalIgnoreCase) ? 0 : 1)];
        }
    }

    private string PreferredHost(string host)
    {
        var good = Volatile.Read(ref _good);
        return good is not null && IsMirror(host) ? good : host;
    }

    private bool IsMirror(string host)
    {
        lock (_gate) return _mirrors.Contains(host, StringComparer.OrdinalIgnoreCase);
    }

    private void MarkBad(string host)
    {
        lock (_gate)
        {
            _badUntil[host] = DateTime.UtcNow + BadFor;
            if (string.Equals(_good, host, StringComparison.OrdinalIgnoreCase)) _good = null;
        }
    }

    private void AddHeaders(HttpRequestMessage request)
    {
        foreach (var (name, value) in headers)
            if (!request.Headers.ContainsKey(name)) request.Headers.TryAppendWithoutValidation(name, value);
    }

    private static HttpRequestMessage Clone(HttpRequestMessage request, Uri uri)
    {
        var copy = new HttpRequestMessage(request.Method, uri);
        foreach (var (name, value) in request.Headers) copy.Headers.TryAppendWithoutValidation(name, value);
        return copy;
    }

    private static bool IsPlaylist(Uri uri) => uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);

    public void Dispose() => _inner.Dispose();
}
