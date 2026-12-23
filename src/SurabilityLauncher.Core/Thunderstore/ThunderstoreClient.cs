using System.Text.Json;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Util;

namespace SurabilityLauncher.Core.Thunderstore;

public sealed class TsPackageInfo
{
    public string Namespace { get; set; } = "";
    public string Name { get; set; } = "";
    public string FullName { get; set; } = "";
    public TsVersionInfo? Latest { get; set; }
}

public sealed class TsVersionInfo
{
    public string? Name { get; set; }
    public string? FullName { get; set; }
    public string? Description { get; set; }
    public string? VersionNumber { get; set; }
    public List<string> Dependencies { get; set; } = new();
    public string? DownloadUrl { get; set; }
    public long? Downloads { get; set; }
    public long? FileSize { get; set; }
}

/// <summary>Package from the community index (<c>/c/valheim/api/v1/package/</c>), used by "Cari mod".</summary>
public sealed class TsIndexPackage
{
    public string Name { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Owner { get; set; } = "";
    public string? PackageUrl { get; set; }
    public bool IsDeprecated { get; set; }
    public List<string> Categories { get; set; } = new();
    public List<TsVersionInfo> Versions { get; set; } = new();

    public TsVersionInfo? LatestVersion => Versions.FirstOrDefault();
    public long TotalDownloads => Versions.Sum(v => v.Downloads ?? 0);
}

public interface IThunderstoreClient
{
    /// <summary>Returns the local zip for a pinned package version, downloading it into the cache if needed.</summary>
    Task<string> GetPackageZipAsync(PackageRef pkg, IProgress<(long Received, long? Total)>? progress, CancellationToken ct);
    Task<string?> GetLatestVersionAsync(string author, string name, CancellationToken ct);
}

public sealed class ThunderstoreClient : IThunderstoreClient
{
    private readonly DataPaths _paths;

    public ThunderstoreClient(DataPaths paths) => _paths = paths;

    public const string IndexUrl = "https://thunderstore.io/c/valheim/api/v1/package/";

    /// <summary>One writer of <c>thunderstore-index.json</c> at a time ("Cari mod" and the update check share it).</summary>
    public static readonly SemaphoreSlim IndexGate = new(1, 1);

    public static string DownloadUrl(PackageRef pkg) =>
        $"https://thunderstore.io/package/download/{pkg.Author}/{pkg.Name}/{pkg.Version}/";

    public string CachePath(PackageRef pkg) => Path.Combine(_paths.ThunderstoreCacheDir, $"{pkg.FullName}.zip");

    public async Task<string> GetPackageZipAsync(PackageRef pkg, IProgress<(long Received, long? Total)>? progress, CancellationToken ct)
    {
        if (pkg.Version is null) throw new ArgumentException("Versi paket wajib diisi.", nameof(pkg));
        var dest = CachePath(pkg);
        if (File.Exists(dest) && IsValidZip(dest)) return dest;
        AppLog.Info($"Downloading {pkg.FullName}");
        await Http.DownloadFileAsync(DownloadUrl(pkg), dest, progress, ct).ConfigureAwait(false);
        if (!IsValidZip(dest))
        {
            File.Delete(dest);
            throw new InvalidDataException($"File unduhan {pkg.FullName} bukan zip yang valid.");
        }
        return dest;
    }

    private static bool IsValidZip(string path)
    {
        try
        {
            using var z = System.IO.Compression.ZipFile.OpenRead(path);
            return z.Entries.Count > 0;
        }
        catch (InvalidDataException) { return false; }
        catch (IOException) { return false; }
    }

    public async Task<string?> GetLatestVersionAsync(string author, string name, CancellationToken ct)
    {
        var url = $"https://thunderstore.io/api/experimental/package/{author}/{name}/";
        var json = await Http.Client.GetStringAsync(url, ct).ConfigureAwait(false);
        var info = JsonUtil.DeserializeTolerant<TsPackageInfo>(json);
        return info?.Latest?.VersionNumber;
    }

    /// <summary>Loads the community index from cache, refreshing it when older than a day (~15k packages, ~25 s).</summary>
    public async Task<IReadOnlyList<TsIndexPackage>> GetIndexAsync(bool forceRefresh, CancellationToken ct)
    {
        var file = _paths.ThunderstoreIndexFile;
        var fresh = File.Exists(file) && DateTime.Now - File.GetLastWriteTime(file) < TimeSpan.FromDays(1);
        if (forceRefresh || !fresh)
        {
            await IndexGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // The update check may have refreshed it while we waited.
                var freshNow = File.Exists(file) && DateTime.Now - File.GetLastWriteTime(file) < TimeSpan.FromDays(1);
                if (forceRefresh || !freshNow) await Http.DownloadFileAsync(IndexUrl, file, null, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException && File.Exists(file))
            {
                AppLog.Warn($"Thunderstore index refresh failed, using cache: {ex.Message}");
            }
            finally
            {
                IndexGate.Release();
            }
        }
        if (!File.Exists(file)) return Array.Empty<TsIndexPackage>();
        // Shared so the update check can replace the file meanwhile (it is replaced by a move, never written in place).
        await using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
        try
        {
            return await JsonSerializer.DeserializeAsync<List<TsIndexPackage>>(s, JsonUtil.SnakeOptions, ct).ConfigureAwait(false)
                   ?? new List<TsIndexPackage>();
        }
        catch (JsonException)
        {
            var text = JsonUtil.SanitizeControlChars(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false));
            return JsonSerializer.Deserialize<List<TsIndexPackage>>(text, JsonUtil.SnakeOptions) ?? new List<TsIndexPackage>();
        }
    }
}
