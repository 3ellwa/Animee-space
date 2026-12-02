using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using MySpace.Core.Api;
using MySpace.Core.Models;
using MySpace.Core.Library;
using MySpace.Core.Sites;

namespace MySpace.Core.Account;

public sealed record AccountUser(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("name")] string Name);

/// <summary>A signed-in session: who, and the <c>am_session</c> token the sites issued.</summary>
public sealed record AccountSession(AccountUser User, string Token);

public sealed class LibraryResponse
{
    [JsonPropertyName("rows")] public List<LibraryRow> Rows { get; set; } = [];
    [JsonPropertyName("prefs")] public int Prefs { get; set; }
    [JsonPropertyName("now")] public long Now { get; set; }
}

internal sealed class UserResponse
{
    [JsonPropertyName("user")] public AccountUser? User { get; set; }
}

internal sealed class Credentials
{
    [JsonPropertyName("username")] public string Username { get; set; } = "";
    [JsonPropertyName("password")] public string Password { get; set; } = "";
}

internal sealed class SyncRequest
{
    [JsonPropertyName("rows")] public List<LibraryRow> Rows { get; set; } = [];
    [JsonPropertyName("prefs")][JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Prefs { get; set; }
}

[JsonSerializable(typeof(LibraryResponse))]
[JsonSerializable(typeof(UserResponse))]
[JsonSerializable(typeof(Credentials))]
[JsonSerializable(typeof(SyncRequest))]
[JsonSerializable(typeof(ApiError))]
internal sealed partial class AccountJson : JsonSerializerContext;

/// <summary>
/// The sites' account API (functions/_lib/account.js). One account and one session token serve all
/// three sites: the cookie is issued for animee.space and its subdomains, and the app sends it itself.
/// The password is only ever sent to animee.space over HTTPS and is never stored.
/// </summary>
public sealed class AccountClient(HttpClient http)
{
    public const string CookieName = "am_session";
    private static readonly Uri AuthHost = SiteInfo.Animee.Host;

    public Task<AccountSession> SignInAsync(string username, string password, CancellationToken ct = default)
        => AuthenticateAsync("api/auth/login", username, password, ct);

    public Task<AccountSession> RegisterAsync(string username, string password, CancellationToken ct = default)
        => AuthenticateAsync("api/auth/register", username, password, ct);

    private async Task<AccountSession> AuthenticateAsync(string path, string username, string password, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(AuthHost, path))
        {
            Content = JsonContent.Create(new Credentials { Username = username.Trim().ToLowerInvariant(), Password = password }, AccountJson.Default.Credentials),
        };
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadFromJsonAsync(AccountJson.Default.UserResponse, ct).ConfigureAwait(false);
        var token = ReadSessionCookie(response);
        if (body?.User is null || token is null) throw new ApiException("The server did not start a session. Try again.", response.StatusCode);
        return new AccountSession(body.User, token);
    }

    /// <summary>Who the token belongs to, or null when it has expired or was signed out everywhere.</summary>
    public async Task<AccountUser?> GetUserAsync(string token, CancellationToken ct = default)
    {
        using var request = Authorized(HttpMethod.Get, new Uri(AuthHost, "api/auth/me"), token);
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadFromJsonAsync(AccountJson.Default.UserResponse, ct).ConfigureAwait(false);
        return body?.User;
    }

    public async Task SignOutAsync(string token, bool everywhere, CancellationToken ct = default)
    {
        using var request = Authorized(HttpMethod.Post, new Uri(AuthHost, everywhere ? "api/auth/logout-all" : "api/auth/logout"), token);
        request.Content = JsonContent.Create(new SyncRequest(), AccountJson.Default.SyncRequest);
        using var _ = await SendAsync(request, ct).ConfigureAwait(false);
    }

    public async Task<LibraryResponse> GetLibraryAsync(Site site, string token, CancellationToken ct = default)
    {
        using var request = Authorized(HttpMethod.Get, new Uri(SiteInfo.Of(site).Host, "api/me/library"), token);
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(AccountJson.Default.LibraryResponse, ct).ConfigureAwait(false)
            ?? throw new ApiException("Empty reply from the server.");
    }

    public async Task<LibraryResponse> SyncAsync(Site site, string token, List<LibraryRow> rows, int? prefs, CancellationToken ct = default)
    {
        using var request = Authorized(HttpMethod.Post, new Uri(SiteInfo.Of(site).Host, "api/me/sync"), token);
        request.Content = JsonContent.Create(new SyncRequest { Rows = rows, Prefs = prefs }, AccountJson.Default.SyncRequest);
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(AccountJson.Default.LibraryResponse, ct).ConfigureAwait(false)
            ?? throw new ApiException("Empty reply from the server.");
    }

    private static HttpRequestMessage Authorized(HttpMethod method, Uri uri, string token)
    {
        if (!IsValidToken(token)) throw new ApiException("Not signed in", HttpStatusCode.Unauthorized);
        var request = new HttpRequestMessage(method, uri);
        request.Headers.TryAddWithoutValidation("Cookie", $"{CookieName}={token}");
        return request;
    }

    /// <summary>Tokens are base64url payload "." signature; anything else is refused before it is sent.</summary>
    internal static bool IsValidToken(string? token)
        => !string.IsNullOrEmpty(token) && token.Length <= 4096 && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '=');

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Accept.ParseAdd("application/json");
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, ct).ConfigureAwait(false); }
        catch (HttpRequestException error) { throw new ApiException("Can't reach the server. Check your connection.", null, error); }
        catch (TaskCanceledException error) when (!ct.IsCancellationRequested) { throw new ApiException("The server took too long to answer.", null, error); }
        if (response.IsSuccessStatusCode) return response;

        var status = (int)response.StatusCode;
        string? message = null;
        try { message = (await response.Content.ReadFromJsonAsync(AccountJson.Default.ApiError, ct).ConfigureAwait(false))?.Error; }
        catch (Exception error) when (error is System.Text.Json.JsonException or NotSupportedException) { /* not JSON: use the status text below */ }
        response.Dispose();
        throw new ApiException(message ?? (response.StatusCode == HttpStatusCode.TooManyRequests ? "Too many attempts. Wait a minute and try again." : $"Request failed ({status})"), response.StatusCode);
    }

    internal static string? ReadSessionCookie(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var cookies)) return null;
        foreach (var cookie in cookies)
        {
            var first = cookie.Split(';', 2)[0].Trim();
            if (!first.StartsWith(CookieName + "=", StringComparison.Ordinal)) continue;
            var value = first[(CookieName.Length + 1)..];
            return IsValidToken(value) ? value : null;
        }
        return null;
    }
}
