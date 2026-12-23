using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Thunderstore;
using SurabilityLauncher.Core.Util;

namespace SurabilityLauncher.Core.Updates;

public sealed record UpdateCheckRequest(Profile Profile, ManifestFetchResult? Manifest, bool IsAdmin, bool Force);

/// <summary>
/// Builds the <see cref="UpdateReport"/> behind the banners: manifest vs profile, own plugins, Thunderstore versions of
/// every package in the profile, and the launcher's own release. Thunderstore and GitHub answers are cached on disk
/// (<c>cache/update-check.json</c>, a fetch time per entry) for <see cref="CacheTtl"/> so reopening the app doesn't hammer the APIs;
/// <see cref="UpdateCheckRequest.Force"/> ("Cek update") bypasses the cache. Network errors end up in
/// <see cref="UpdateReport.Errors"/>, never as exceptions.
/// </summary>
public sealed class UpdateCheckService
{
    public static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan IndexMaxAge = TimeSpan.FromDays(1);
    public const string ExeAssetName = "SurabilityLauncher-win-x64.exe";
    /// <summary>Per-package API calls in flight at once (Thunderstore answers 429 to bursts).</summary>
    public const int Parallel = 2;
    /// <summary>Retries of one package after a 429/503, each waiting Retry-After (or 2 s, 4 s, 8 s).</summary>
    public const int MaxRetries = 3;
    public static readonly TimeSpan MaxRetryWait = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly DataPaths _paths;
    private readonly string _currentVersion;
    private readonly Func<DateTimeOffset> _now;
    private readonly SemaphoreSlim _cacheGate = new(1, 1);
    private DateTimeOffset _indexFailedAt = DateTimeOffset.MinValue;

    public UpdateCheckService(HttpClient http, DataPaths paths, string currentVersion, Func<DateTimeOffset>? clock = null)
    {
        _http = http;
        _paths = paths;
        _currentVersion = currentVersion;
        _now = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string CacheFile => Path.Combine(_paths.CacheDir, "update-check.json");

    public string ThunderstoreApiBase { get; init; } = "https://thunderstore.io/api/experimental/package/";
    public string ThunderstoreIndexUrl { get; init; } = ThunderstoreClient.IndexUrl;
    public string ReleaseApiUrl { get; init; } = AppInfo.LatestReleaseApiUrl;
    /// <summary>Backoff wait; replaced in tests.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public async Task<UpdateReport> CheckAsync(UpdateCheckRequest req, CancellationToken ct)
    {
        var manifest = req.Manifest?.Manifest;
        var errors = new List<string>();
        if (req.Manifest is { Error: { } mErr })
            errors.Add(manifest == null ? $"manifest: {mErr}" : $"manifest (pakai cache): {mErr}");
        ModsState state;
        try
        {
            state = req.Profile.LoadState();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add($"profil {req.Profile.Name}: {ex.Message}");
            state = new ModsState();
        }

        await _cacheGate.WaitAsync(ct).ConfigureAwait(false);
        UpdateCache cache;
        bool fetched;
        try
        {
            // Every entry carries its own fetch time, so a profile switch never shows another profile's old data as fresh.
            cache = LoadCache() ?? new UpdateCache();
            var now = _now();
            bool Stale(DateTimeOffset at) => req.Force || now - at >= CacheTtl;
            var ids = state.Mods.Where(UpdateReport.IsThunderstorePackage).Select(m => m.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var due = ids.Where(id => !cache.Thunderstore.TryGetValue(id, out var e) || Stale(e.FetchedAt)).ToList();
            var launcherDue = Stale(cache.LauncherCheckedAt);
            fetched = due.Count > 0 || launcherDue;

            if (due.Count > 0)
            {
                // Failed lookups keep their old entry (and old time), so the next periodic check retries them.
                var (found, tsError) = await LookupThunderstoreAsync(due, ct).ConfigureAwait(false);
                foreach (var (id, v) in found) cache.Thunderstore[id] = v with { FetchedAt = now };
                if (tsError != null) errors.Add($"Thunderstore: {tsError}");
            }
            if (launcherDue)
            {
                var (release, tag, relError) = await FetchLatestReleaseAsync(ct).ConfigureAwait(false);
                if (relError == null)
                {
                    cache.Launcher = release;
                    cache.LauncherTag = tag;
                    cache.LauncherCheckedAt = now;
                }
                else errors.Add($"rilis launcher: {relError}");
            }
            if (fetched) SaveCache(cache);
        }
        finally
        {
            _cacheGate.Release();
        }

        var report = new UpdateReport
        {
            ProfileName = req.Profile.Name,
            CheckedAt = fetched ? _now() : cache.LauncherCheckedAt,
            IsAdmin = req.IsAdmin,
            Manifest = manifest == null ? null : UpdateReport.ComposeManifest(manifest, state, req.Profile, req.Manifest!.FromCache, req.IsAdmin),
            Launcher = cache.Launcher != null && cache.LauncherTag != null && ReleaseChecker.IsNewer(cache.LauncherTag, _currentVersion) ? cache.Launcher : null,
            FromCache = !fetched,
        };
        report.Thunderstore.AddRange(UpdateReport.CompareThunderstore(state, manifest, cache.Thunderstore, req.IsAdmin));
        report.Errors.AddRange(errors);
        return report;
    }

    // ---- Thunderstore -------------------------------------------------------------------------------------------

    /// <summary>
    /// The community index (same file "Cari mod" uses) when it is younger than <see cref="IndexMaxAge"/>, otherwise it is
    /// downloaded once. Only packages missing from it hit the per-package API: at most <see cref="Parallel"/> at a time,
    /// backing off on 429/503 as Retry-After says. A 429/503 that outlasts the retries stops the remaining lookups for this check.
    /// </summary>
    private async Task<(Dictionary<string, TsLatest> Found, string? Error)> LookupThunderstoreAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        var found = new Dictionary<string, TsLatest>(StringComparer.OrdinalIgnoreCase);
        var fromIndex = await TryReadIndexAsync(ids, ct).ConfigureAwait(false);
        if (fromIndex == null && await TryDownloadIndexAsync(ct).ConfigureAwait(false))
            fromIndex = await TryReadIndexAsync(ids, ct).ConfigureAwait(false);
        if (fromIndex != null)
            foreach (var (id, v) in fromIndex) found[id] = v;

        var rest = ids.Where(id => !found.ContainsKey(id)).ToList();
        AppLog.Info($"Thunderstore check: {found.Count} from index{(fromIndex == null ? " (unavailable)" : "")}, {rest.Count} via API");
        if (rest.Count == 0) return (found, null);

        var gate = new SemaphoreSlim(Parallel);
        var failures = 0;
        var throttled = 0; // 1 once a 429/503 survived the retries: don't keep hammering (or hold "Cek update" for minutes)
        string? lastError = null;
        var tasks = rest.Select(async id =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref throttled) == 1)
                {
                    Interlocked.Increment(ref failures);
                    return;
                }
                var v = await FetchPackageWithRetryAsync(id, ct).ConfigureAwait(false);
                lock (found) found[id] = v;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
            {
                Interlocked.Increment(ref failures);
                if (ex is RetryLaterException) Volatile.Write(ref throttled, 1);
                lastError = ex is TaskCanceledException ? "waktu habis" : ex.Message;
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
        if (failures > 0) AppLog.Warn($"Thunderstore lookup: {failures}/{rest.Count} failed, last: {lastError}");
        return (found, failures == 0 ? null : failures == rest.Count ? lastError : $"{failures} paket gagal dicek ({lastError})");
    }

    private async Task<TsLatest> FetchPackageWithRetryAsync(string id, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await FetchPackageAsync(id, ct).ConfigureAwait(false);
            }
            catch (RetryLaterException ex) when (attempt < MaxRetries)
            {
                var wait = ex.RetryAfter ?? TimeSpan.FromSeconds(2 << attempt);
                if (wait > MaxRetryWait) wait = MaxRetryWait;
                AppLog.Info($"Thunderstore {id}: HTTP {(int)ex.StatusCode!}, retry in {wait.TotalSeconds:0.#} s");
                await Delay(wait, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>429/503 from Thunderstore, with the server's Retry-After when it sent one.</summary>
    private sealed class RetryLaterException(HttpStatusCode code, TimeSpan? retryAfter)
        : HttpRequestException($"HTTP {(int)code}", null, code)
    {
        public TimeSpan? RetryAfter { get; } = retryAfter;
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage resp)
    {
        var h = resp.Headers.RetryAfter;
        if (h?.Delta is { } d) return d < TimeSpan.Zero ? TimeSpan.Zero : d;
        if (h?.Date is { } date)
        {
            var d2 = date - DateTimeOffset.UtcNow;
            return d2 < TimeSpan.Zero ? TimeSpan.Zero : d2;
        }
        return null;
    }

    /// <summary>Downloads the community index into the cache (shared with "Cari mod"). False when it failed.</summary>
    private async Task<bool> TryDownloadIndexAsync(CancellationToken ct)
    {
        await ThunderstoreClient.IndexGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsIndexFresh()) return true; // "Cari mod" refreshed it while we waited
            if (_now() - _indexFailedAt < CacheTtl) return false; // failed recently: don't retry a ~180 MB download every check
            AppLog.Info("Thunderstore index is stale or missing, downloading it once for the update check");
            await Http.DownloadFileAsync(_http, ThunderstoreIndexUrl, _paths.ThunderstoreIndexFile, null, ct).ConfigureAwait(false);
            // Stamp it with our clock so the freshness check agrees with it (tests run on a fake clock).
            File.SetLastWriteTimeUtc(_paths.ThunderstoreIndexFile, _now().UtcDateTime);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Thunderstore index download failed, using the per-package API: {ex.Message}");
            _indexFailedAt = _now();
            return false;
        }
        finally
        {
            ThunderstoreClient.IndexGate.Release();
        }
    }

    private bool IsIndexFresh()
    {
        var file = _paths.ThunderstoreIndexFile;
        return File.Exists(file) && _now() - new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero) <= IndexMaxAge;
    }

    private async Task<TsLatest> FetchPackageAsync(string id, CancellationToken ct)
    {
        var r = PackageRef.Parse(id);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        using var resp = await _http.GetAsync($"{ThunderstoreApiBase}{r.Author}/{r.Name}/", cts.Token).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return new TsLatest(null, null, null);
        if (resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            throw new RetryLaterException(resp.StatusCode, RetryAfter(resp));
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)resp.StatusCode}", null, resp.StatusCode);
        var json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        var node = JsonNode.Parse(JsonUtil.SanitizeControlChars(json));
        var latest = node?["latest"];
        return new TsLatest(
            latest?["version_number"]?.GetValue<string>(),
            latest?["description"]?.GetValue<string>(),
            node?["package_url"]?.GetValue<string>());
    }

    private sealed class IndexPackage
    {
        public string FullName { get; set; } = "";
        public string? PackageUrl { get; set; }
        public List<IndexVersion> Versions { get; set; } = new();
    }

    private sealed class IndexVersion
    {
        public string? VersionNumber { get; set; }
        public string? Description { get; set; }
    }

    /// <summary>Streams the (large) cached community index and keeps only the wanted packages. Null when stale/missing/unreadable.</summary>
    private async Task<Dictionary<string, TsLatest>?> TryReadIndexAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        var file = _paths.ThunderstoreIndexFile;
        if (!IsIndexFresh()) return null;
        var wanted = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, TsLatest>(StringComparer.OrdinalIgnoreCase);
        try
        {
            await using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
            await foreach (var p in JsonSerializer.DeserializeAsyncEnumerable<IndexPackage>(s, JsonUtil.SnakeOptions, ct).ConfigureAwait(false))
            {
                if (p == null || !wanted.Contains(p.FullName)) continue;
                var v = p.Versions.FirstOrDefault();
                result[p.FullName] = new TsLatest(v?.VersionNumber, v?.Description, p.PackageUrl);
                if (result.Count == wanted.Count) break;
            }
            return result;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Thunderstore index unreadable for update check, using the API: {ex.Message}");
            return null;
        }
    }

    // ---- Launcher release ---------------------------------------------------------------------------------------

    private async Task<(LauncherRelease? Release, string? Tag, string? Error)> FetchLatestReleaseAsync(CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var resp = await _http.GetAsync(ReleaseApiUrl, cts.Token).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotFound) return (null, null, null); // no release yet
            if (!resp.IsSuccessStatusCode) return (null, null, $"HTTP {(int)resp.StatusCode}");
            var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            var tag = json?["tag_name"]?.GetValue<string>();
            var page = json?["html_url"]?.GetValue<string>();
            if (tag == null || page == null) return (null, null, "jawaban GitHub tidak lengkap");
            string? exe = null;
            if (json?["assets"] is JsonArray assets)
                exe = assets.FirstOrDefault(a => string.Equals(a?["name"]?.GetValue<string>(), ExeAssetName, StringComparison.OrdinalIgnoreCase))
                    ?["browser_download_url"]?.GetValue<string>();
            return (new LauncherRelease(tag.TrimStart('v', 'V'), page, exe), tag, null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return (null, null, ex is TaskCanceledException ? "waktu habis" : ex.Message);
        }
    }

    // ---- Cache --------------------------------------------------------------------------------------------------

    private sealed class UpdateCache
    {
        public Dictionary<string, TsLatest> Thunderstore { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public LauncherRelease? Launcher { get; set; }
        public string? LauncherTag { get; set; }
        public DateTimeOffset LauncherCheckedAt { get; set; }
    }

    private UpdateCache? LoadCache()
    {
        try
        {
            if (!File.Exists(CacheFile)) return null;
            var c = JsonSerializer.Deserialize<UpdateCache>(File.ReadAllText(CacheFile), JsonUtil.Options);
            if (c == null) return null;
            c.Thunderstore = new Dictionary<string, TsLatest>(c.Thunderstore ?? new(), StringComparer.OrdinalIgnoreCase);
            return c;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Warn($"update-check.json unreadable, ignoring: {ex.Message}");
            return null;
        }
    }

    private void SaveCache(UpdateCache cache)
    {
        try
        {
            Directory.CreateDirectory(_paths.CacheDir);
            FileUtil.WriteAllTextAtomic(CacheFile, JsonSerializer.Serialize(cache, JsonUtil.Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Could not write update-check.json: {ex.Message}");
        }
    }
}
