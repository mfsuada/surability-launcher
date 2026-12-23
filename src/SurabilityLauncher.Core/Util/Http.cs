using System.Net;
using System.Net.Http.Headers;

namespace SurabilityLauncher.Core.Util;

public static class Http
{
    private static readonly Lazy<HttpClient> Shared = new(() => Create());

    public static HttpClient Client => Shared.Value;

    public static HttpClient Create(TimeSpan? timeout = null)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        var c = new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromMinutes(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return c;
    }

    /// <summary>Downloads to <paramref name="dest"/> via a temp file, reporting (received, total) bytes.</summary>
    public static Task DownloadFileAsync(string url, string dest, IProgress<(long Received, long? Total)>? progress, CancellationToken ct) =>
        DownloadFileAsync(Client, url, dest, progress, ct);

    public static async Task DownloadFileAsync(HttpClient client, string url, string dest, IProgress<(long Received, long? Total)>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var tmp = dest + ".part";
        try
        {
            using (var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                    throw new HttpRequestException($"Download gagal ({(int)resp.StatusCode}) untuk {url}", null, resp.StatusCode);
                var total = resp.Content.Headers.ContentLength;
                await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var dst = File.Create(tmp);
                var buffer = new byte[1 << 16];
                long received = 0;
                var lastReport = 0L;
                int read;
                while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
                    if (received - lastReport > 512 * 1024)
                    {
                        lastReport = received;
                        progress?.Report((received, total));
                    }
                }
                progress?.Report((received, total));
            }
            File.Move(tmp, dest, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }
}
