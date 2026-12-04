using System.Runtime.InteropServices.WindowsRuntime;
using MySpace.Core.Downloads;
using Windows.Foundation;
using Windows.Web.Http;
using Windows.Web.Http.Filters;
using Windows.Web.Http.Headers;
using HttpRequestMessage = Windows.Web.Http.HttpRequestMessage;
using HttpResponseMessage = Windows.Web.Http.HttpResponseMessage;
using HttpProgress = Windows.Web.Http.HttpProgress;

namespace MySpace.Services;

/// <summary>
/// The web client the player gets for a downloaded episode: it answers the made-up
/// <see cref="DownloadedSource.Host"/> addresses from the downloads folder and never goes online.
/// </summary>
public sealed class LocalHlsFilter(DownloadFolder folder) : IHttpFilter
{
    public IAsyncOperationWithProgress<HttpResponseMessage, HttpProgress> SendRequestAsync(HttpRequestMessage request)
        => AsyncInfo.Run<HttpResponseMessage, HttpProgress>(async (ct, _) =>
        {
            var file = DownloadedSource.FileFor(folder, request.RequestUri);
            if (file is null || !File.Exists(file))
            {
                Log.Warn($"player: downloaded file missing: {request.RequestUri.AbsolutePath}");
                return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request };
            }
            var bytes = await File.ReadAllBytesAsync(file, ct);
            var content = new HttpBufferContent(bytes.AsBuffer());
            content.Headers.ContentType = new HttpMediaTypeHeaderValue(
                file.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ? "application/vnd.apple.mpegurl" : "video/mp2t");
            return new HttpResponseMessage(HttpStatusCode.Ok) { Content = content, RequestMessage = request };
        });

    public void Dispose() { }
}
