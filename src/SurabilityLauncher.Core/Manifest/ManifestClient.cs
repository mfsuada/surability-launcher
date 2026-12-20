using SurabilityLauncher.Core.Util;

namespace SurabilityLauncher.Core.Manifest;

public sealed record ManifestFetchResult(SyncManifest? Manifest, bool FromCache, string? Error);

/// <summary>Fetches the published manifest; falls back to the last good copy when offline.</summary>
public sealed class ManifestClient
{
    private readonly DataPaths _paths;

    public ManifestClient(DataPaths paths) => _paths = paths;

    public async Task<ManifestFetchResult> FetchAsync(string url, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            // Cache-buster: raw.githubusercontent.com caches for ~5 minutes.
            var sep = url.Contains('?') ? '&' : '?';
            var json = await Http.Client.GetStringAsync($"{url}{sep}t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}", cts.Token).ConfigureAwait(false);
            var manifest = SyncManifest.Parse(json);
            try
            {
                Directory.CreateDirectory(_paths.CacheDir);
                FileUtil.WriteAllTextAtomic(_paths.ManifestCacheFile, json);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Another launcher instance writing the same cache must not turn a good fetch into a failure.
                AppLog.Warn($"Manifest cache not written: {ex.Message}");
            }
            return new ManifestFetchResult(manifest, false, null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or InvalidDataException or System.Text.Json.JsonException)
        {
            AppLog.Warn($"Manifest fetch failed: {ex.Message}");
            var cached = LoadCached();
            return new ManifestFetchResult(cached, cached != null, ex.Message);
        }
    }

    public SyncManifest? LoadCached()
    {
        try
        {
            return File.Exists(_paths.ManifestCacheFile) ? SyncManifest.Parse(File.ReadAllText(_paths.ManifestCacheFile)) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
