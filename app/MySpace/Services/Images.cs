using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace MySpace.Services;

/// <summary>
/// Image sources decoded at the size they are shown, so a page of posters stays light in memory.
/// Only https addresses are loaded (the API client already dropped anything else).
/// </summary>
public static class Images
{
    public static ImageSource? Poster(string? address) => Load(address, 320);
    public static ImageSource? Backdrop(string? address) => Load(address, 1600);
    public static ImageSource? Thumb(string? address) => Load(address, 120);

    private static ImageSource? Load(string? address, int decodeWidth)
    {
        if (string.IsNullOrEmpty(address) || !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return null;
        return new BitmapImage { UriSource = uri, DecodePixelWidth = decodeWidth, DecodePixelType = DecodePixelType.Logical };
    }
}
