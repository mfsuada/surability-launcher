using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Profiles;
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
    private const int Parallel = 4;

    private readonly HttpClient _http;
    private readonly DataPaths _paths;
    private readonly string _currentVersion;
    private readonly Func<DateTimeOffset> _now;
    private readonly SemaphoreSlim _cacheGate = new(1, 1);

    public UpdateCheckService(HttpClient http, DataPaths paths, string currentVersion, Func<DateTimeOffset>? clock = null)
    {
        _http = http;
        _paths = paths;
        _currentVersion = currentVersion;
        _now = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string CacheFile => Path.Combine(_paths.CacheDir, "update-check.json");

    public string ThunderstoreApiBase { get; init; } = "https://thunderstore.io/api/experimental/package/";
    public string ReleaseApiUrl { get; init; } = AppInfo.LatestReleaseApiUrl;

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
            Manifest = manifest == null ? null : UpdateReport.ComposeManifest(manifest, state, req.Profile, req.Manifest!.FromCache),
            Launcher = cache.Launcher != null && cache.LauncherTag != null && ReleaseChecker.IsNewer(cache.LauncherTag, _currentVersion) ? cache.Launcher : null,
            FromCache = !fetched,
        };
        report.Thunderstore.AddRange(UpdateReport.CompareThunderstore(state, manifest, cache.Thunderstore));
        report.Errors.AddRange(errors);
        return report;
    }

    // ---- Thunderstore -------------------------------------------------------------------------------------------

    /// <summary>Uses the community index when it is fresh (same file "Cari mod" downloads), the per-package API otherwise.</summary>
    private async Task<(Dictionary<string, TsLatest> Found, string? Error)> LookupThunderstoreAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        var found = new Dictionary<string, TsLatest>(StringComparer.OrdinalIgnoreCase);
        var fromIndex = await TryReadIndexAsync(ids, ct).ConfigureAwait(false);
        if (fromIndex != null)
            foreach (var (id, v) in fromIndex) found[id] = v;

        var rest = ids.Where(id => !found.ContainsKey(id)).ToList();
        if (rest.Count == 0) return (found, null);

        var gate = new SemaphoreSlim(Parallel);
        var failures = 0;
        string? lastError = null;
        var tasks = rest.Select(async id =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var v = await FetchPackageAsync(id, ct).ConfigureAwait(false);
                lock (found) found[id] = v;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
            {
                Interlocked.Increment(ref failures);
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

    private async Task<TsLatest> FetchPackageAsync(string id, CancellationToken ct)
    {
        var r = PackageRef.Parse(id);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        using var resp = await _http.GetAsync($"{ThunderstoreApiBase}{r.Author}/{r.Name}/", cts.Token).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return new TsLatest(null, null, null);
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
        if (!File.Exists(file) || _now() - new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero) > IndexMaxAge) return null;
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
