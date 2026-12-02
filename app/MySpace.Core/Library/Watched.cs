namespace MySpace.Core.Library;

/// <summary>
/// Watched episode numbers ↔ the server's compact form: base64 of a bitset, bit (n-1) for episode n,
/// least significant bit first, trailing zero bytes trimmed (store.js toBits / account.js bitsEncode).
/// </summary>
public static class Watched
{
    /// <summary>The server refuses longer bitsets (~8,000 episodes).</summary>
    public const int MaxEpisode = 8000;

    public static string? Encode(IEnumerable<int> episodes)
    {
        var numbers = episodes.Where(n => n is > 0 and <= MaxEpisode).ToArray();
        if (numbers.Length == 0) return null;
        var bytes = new byte[(numbers.Max() + 7) / 8];
        foreach (var n in numbers) bytes[(n - 1) >> 3] |= (byte)(1 << ((n - 1) & 7));
        return Convert.ToBase64String(bytes);
    }

    public static SortedSet<int> Decode(string? base64)
    {
        var result = new SortedSet<int>();
        if (string.IsNullOrEmpty(base64)) return result;
        byte[] bytes;
        try { bytes = Convert.FromBase64String(base64); }
        catch (FormatException) { return result; }
        for (var i = 0; i < bytes.Length; i++)
            for (var bit = 0; bit < 8; bit++)
                if ((bytes[i] & (1 << bit)) != 0) result.Add(i * 8 + bit + 1);
        return result;
    }
}
