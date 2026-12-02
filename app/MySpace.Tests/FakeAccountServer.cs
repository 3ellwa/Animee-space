using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySpace.Core.Library;

namespace MySpace.Tests;

/// <summary>
/// A port of the sites' account API (functions/_lib/account.js) for tests: one user, one library
/// per host, the same row cleaning and merge rules.
/// </summary>
public sealed class FakeAccountServer : HttpMessageHandler
{
    public const string Token = "eyJ1IjoxfQ.c2ln";
    public Dictionary<string, Dictionary<string, JsonObject>> Libraries { get; } = new();
    public long Now { get; set; } = 1_800_000_000;
    public int Prefs { get; set; } = 5;
    public bool Offline { get; set; }
    public bool Expired { get; set; }
    public List<string> Calls { get; } = [];
    /// <summary>Runs while a sync request is "in flight" (after it was read, before the reply).</summary>
    public Func<Task>? DuringSync { get; set; }

    public Dictionary<string, JsonObject> Library(string host)
        => Libraries.TryGetValue(host, out var lib) ? lib : Libraries[host] = new(StringComparer.Ordinal);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        Calls.Add($"{request.Method} {uri.Host}{uri.AbsolutePath}");
        if (Offline) throw new HttpRequestException("No route to host");
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);

        if (uri.AbsolutePath == "/api/auth/login")
        {
            var creds = JsonNode.Parse(body)!;
            if ((string?)creds["username"] != "tester" || (string?)creds["password"] != "correct horse")
                return Json("""{"error":"Wrong username or password"}""", HttpStatusCode.Unauthorized);
            var ok = Json("""{"user":{"id":1,"name":"tester"}}""");
            ok.Headers.Add("Set-Cookie", $"am_session={Token}; Path=/; Domain=animee.space; HttpOnly; Secure; SameSite=Lax; Max-Age=2592000");
            return ok;
        }

        var cookie = request.Headers.TryGetValues("Cookie", out var c) ? string.Join(";", c) : "";
        var signedIn = !Expired && cookie.Contains($"am_session={Token}", StringComparison.Ordinal);
        if (uri.AbsolutePath == "/api/auth/me") return Json(signedIn ? """{"user":{"id":1,"name":"tester"}}""" : """{"user":null}""");
        if (uri.AbsolutePath is "/api/auth/logout" or "/api/auth/logout-all") return Json("""{"ok":true}""");
        if (!signedIn) return Json("""{"error":"Not signed in"}""", HttpStatusCode.Unauthorized);

        var lib = Library(uri.Host);
        if (uri.AbsolutePath == "/api/me/library")
            return Json(new JsonObject { ["rows"] = new JsonArray(lib.Values.Select(r => (JsonNode)r.DeepClone()).ToArray()), ["prefs"] = Prefs, ["now"] = Now }.ToJsonString());

        if (uri.AbsolutePath == "/api/me/sync")
        {
            if (request.Content?.Headers.ContentType?.MediaType != "application/json") return Json("""{"error":"Expected JSON"}""", HttpStatusCode.UnsupportedMediaType);
            if (DuringSync is not null) await DuringSync();
            var incoming = (JsonNode.Parse(body)!["rows"] as JsonArray ?? []).Take(200).Select(Clean).OfType<JsonObject>();
            var merged = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var row in incoming)
            {
                var a = (string)row["a"]!;
                var before = merged.GetValueOrDefault(a) ?? lib.GetValueOrDefault(a);
                merged[a] = Merge(before, row);
            }
            var outRows = new JsonArray();
            foreach (var (a, row) in merged)
            {
                if ((int)row["s"]! == 0 && (int)row["ep"]! == 0 && row["w"] is null)
                {
                    lib.Remove(a);
                    var gone = (JsonObject)row.DeepClone();
                    gone["deleted"] = true;
                    outRows.Add(gone);
                    continue;
                }
                lib[a] = row;
                outRows.Add(row.DeepClone());
            }
            return Json(new JsonObject { ["rows"] = outRows, ["prefs"] = Prefs, ["now"] = Now }.ToJsonString());
        }
        return Json("""{"error":"Not found"}""", HttpStatusCode.NotFound);
    }

    private JsonObject? Clean(JsonNode? r)
    {
        var a = r?["a"]?.ToString() ?? "";
        if (a.Length is 0 or > 180) return null;
        var w = r!["w"]?.GetValue<string>();
        return new JsonObject
        {
            ["a"] = a,
            ["s"] = (int?)r["s"] ?? 0,
            ["ep"] = (int?)r["ep"] ?? 0,
            ["t"] = (int?)r["t"] ?? 0,
            ["d"] = (int?)r["d"] ?? 0,
            ["w"] = string.IsNullOrEmpty(w) ? null : w,
            ["u"] = Math.Min((long?)r["u"] ?? 0, Now + 60),
        };
    }

    private static JsonObject Merge(JsonObject? existing, JsonObject incoming)
    {
        if (existing is null) return incoming;
        var newer = (long)incoming["u"]! >= (long)existing["u"]! ? incoming : existing;
        var watched = Watched.Decode((string?)existing["w"]);
        watched.UnionWith(Watched.Decode((string?)incoming["w"]));
        return new JsonObject
        {
            ["a"] = (string)existing["a"]!,
            ["s"] = (int)newer["s"]!,
            ["ep"] = (int)newer["ep"]!,
            ["t"] = (int)newer["t"]!,
            ["d"] = (int)newer["d"]!,
            ["w"] = Watched.Encode(watched),
            ["u"] = Math.Max((long)existing["u"]!, (long)incoming["u"]!),
        };
    }

    public static JsonObject Row(string a, int s, int ep = 0, long u = 0, string? w = null, int t = 0, int d = 0)
        => new() { ["a"] = a, ["s"] = s, ["ep"] = ep, ["t"] = t, ["d"] = d, ["w"] = w, ["u"] = u };

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

public sealed class MemoryTokenStore : MySpace.Core.Account.ISessionTokenStore
{
    public string? Token { get; set; }
    public string? Load() => Token;
    public void Save(string token) => Token = token;
    public void Clear() => Token = null;
}
