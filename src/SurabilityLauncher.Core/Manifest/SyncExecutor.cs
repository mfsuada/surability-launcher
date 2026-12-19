using SurabilityLauncher.Core.Install;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Thunderstore;
using SurabilityLauncher.Core.Util;

namespace SurabilityLauncher.Core.Manifest;

/// <summary>Downloads plugin zips and config files referenced by the manifest (sha256-verified).</summary>
public interface IFileFetcher
{
    Task<string> FetchAsync(string url, string expectedSha256, string cacheFile, IProgress<(long Received, long? Total)>? progress, CancellationToken ct);
}

public sealed class HttpFileFetcher : IFileFetcher
{
    public async Task<string> FetchAsync(string url, string expectedSha256, string cacheFile, IProgress<(long Received, long? Total)>? progress, CancellationToken ct)
    {
        if (!FileUtil.IsSha256Hex(expectedSha256)) throw new InvalidDataException($"sha256 tidak valid di manifest untuk {url}");
        if (File.Exists(cacheFile) && ShaMatches(cacheFile, expectedSha256)) return cacheFile;
        await Http.DownloadFileAsync(url, cacheFile, progress, ct).ConfigureAwait(false);
        if (!ShaMatches(cacheFile, expectedSha256))
        {
            File.Delete(cacheFile);
            throw new InvalidDataException($"sha256 tidak cocok untuk {url}");
        }
        return cacheFile;
    }

    private static bool ShaMatches(string file, string expected) =>
        string.Equals(FileUtil.Sha256OfFile(file), expected, StringComparison.OrdinalIgnoreCase);
}

public sealed record SyncProgress(int Step, int Total, string Message, double? Fraction = null);

public sealed class SyncResult
{
    public List<string> Done { get; } = new();
    public List<string> Failed { get; } = new();
    public List<string> DependenciesAdded { get; } = new();
    public bool Success => Failed.Count == 0;
}

/// <summary>Applies a <see cref="SyncPlan"/>: installs missing/outdated items at the pinned versions and applies configs.</summary>
public sealed class SyncExecutor
{
    private readonly IThunderstoreClient _ts;
    private readonly IFileFetcher _fetcher;
    private readonly DataPaths _paths;

    public SyncExecutor(IThunderstoreClient ts, IFileFetcher fetcher, DataPaths paths)
    {
        _ts = ts;
        _fetcher = fetcher;
        _paths = paths;
    }

    public async Task<SyncResult> ExecuteAsync(Profile profile, SyncManifest manifest, SyncPlan plan, IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        profile.EnsureCreated();
        var state = profile.LoadState();
        var result = new SyncResult();
        var total = plan.Actions.Count;
        var step = 0;

        foreach (var action in plan.Actions)
        {
            ct.ThrowIfCancellationRequested();
            step++;
            var label = action.Describe();
            progress?.Report(new SyncProgress(step, total, label));
            var dl = new Progress<(long Received, long? Total)>(p =>
                progress?.Report(new SyncProgress(step, total, $"{label} — {FormatBytes(p.Received)}{(p.Total is > 0 ? " / " + FormatBytes(p.Total.Value) : "")}",
                    p.Total is > 0 ? (double)p.Received / p.Total.Value : null)));
            try
            {
                await ApplyAsync(profile, state, manifest, action, dl, result, ct).ConfigureAwait(false);
                result.Done.Add(label);
                AppLog.Info($"Sync: {label} OK");
            }
            catch (OperationCanceledException)
            {
                profile.SaveState(state);
                throw;
            }
            catch (Exception ex)
            {
                result.Failed.Add($"{label}: {ex.Message}");
                AppLog.Error($"Sync: {label} failed", ex);
            }
            profile.SaveState(state);
        }

        if (result.Success)
        {
            state.SyncedRevision = manifest.Revision;
            state.SyncedAt = DateTimeOffset.Now;
        }
        profile.SaveState(state);
        return result;
    }

    private async Task ApplyAsync(Profile profile, ModsState state, SyncManifest manifest, SyncAction action,
        IProgress<(long, long?)> dl, SyncResult result, CancellationToken ct)
    {
        switch (action.Kind)
        {
            case SyncActionKind.InstallBepInEx:
            {
                var pkg = PackageRef.Parse($"{manifest.Bepinex.Package}-{manifest.Bepinex.Version}");
                var zip = await _ts.GetPackageZipAsync(pkg, dl, ct).ConfigureAwait(false);
                var bepEntry = PackageInstaller.InstallBepInExPack(profile, zip, pkg);
                state.Mods.RemoveAll(m => m.Kind == ModKind.BepInEx);
                state.Mods.Add(bepEntry);
                break;
            }
            case SyncActionKind.InstallMod:
            case SyncActionKind.UpdateMod:
            {
                var mod = action.Mod!;
                await InstallPackageAsync(profile, state, PackageRef.Parse($"{mod.Package}-{mod.Version}"), dl, ct).ConfigureAwait(false);
                await ResolveDependenciesAsync(profile, state, manifest, mod.Package, result, ct).ConfigureAwait(false);
                break;
            }
            case SyncActionKind.EnableMod:
            case SyncActionKind.EnablePlugin:
            {
                var entry = state.Find(action.Id) ?? throw new InvalidOperationException($"{action.Id} tidak ada di profil.");
                ModToggler.SetEnabled(profile, entry, true);
                break;
            }
            case SyncActionKind.InstallPlugin:
            case SyncActionKind.UpdatePlugin:
            {
                var plugin = action.Plugin!;
                var fileName = Path.GetFileName(new Uri(plugin.Url).AbsolutePath);
                var cache = Path.Combine(_paths.PluginCacheDir, string.IsNullOrEmpty(fileName) ? $"{plugin.Name}-{plugin.Version}.zip" : fileName);
                var zip = await _fetcher.FetchAsync(plugin.Url, plugin.Sha256, cache, dl, ct).ConfigureAwait(false);
                using (var check = System.IO.Compression.ZipFile.OpenRead(zip))
                {
                    var groups = ZipLayout.DetectLocal(check.Entries.Select(e => e.FullName), Path.GetFileNameWithoutExtension(zip),
                        PackageManifest.FromZip(check)?.Name).Groups.Count;
                    if (groups != 1) throw new InvalidDataException($"Zip plugin {plugin.Name} harus berisi tepat satu plugin (format Thunderstore).");
                }
                var old = state.Find(plugin.Name);
                if (old != null)
                {
                    PackageInstaller.Uninstall(profile, old);
                    state.Remove(old.Id);
                }
                var entries = PackageInstaller.InstallLocalFile(profile, zip, ModSource.Manifest, plugin.Sha256);
                if (entries.Count != 1)
                {
                    foreach (var e in entries) PackageInstaller.Uninstall(profile, e);
                    throw new InvalidDataException($"Zip plugin {plugin.Name} harus berisi tepat satu plugin (format Thunderstore).");
                }
                var installed = entries[0];
                installed.Id = plugin.Name;
                installed.Name = plugin.Name;
                installed.Version = plugin.Version;
                installed.Sha256 = plugin.Sha256;
                if (old?.Publish != null) installed.Publish = old.Publish;
                state.Upsert(installed);
                break;
            }
            case SyncActionKind.CreateConfig:
            case SyncActionKind.OverwriteConfig:
            {
                var cfg = action.Config!;
                var cache = Path.Combine(_paths.CacheDir, "config", cfg.Sha256 + ".cfg");
                var src = await _fetcher.FetchAsync(cfg.Url, cfg.Sha256, cache, dl, ct).ConfigureAwait(false);
                var dest = profile.Full($"BepInEx/config/{cfg.File}");
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var cs = state.Config(cfg.File);
                if (File.Exists(dest) && !cs.BackedUp)
                {
                    File.Copy(dest, $"{dest}.bak-{DateTime.Now:yyyyMMdd-HHmmss}");
                    cs.BackedUp = true;
                }
                File.Copy(src, dest, overwrite: true);
                cs.Mode = cfg.Mode;
                break;
            }
        }
    }

    private async Task InstallPackageAsync(Profile profile, ModsState state, PackageRef pkg, IProgress<(long, long?)>? dl, CancellationToken ct)
    {
        var zip = await _ts.GetPackageZipAsync(pkg, dl, ct).ConfigureAwait(false);
        var old = state.Find(pkg.Id);
        if (old != null) PackageInstaller.Uninstall(profile, old);
        var entry = PackageInstaller.InstallThunderstoreZip(profile, zip, pkg, ModSource.Manifest);
        if (old?.Publish != null) entry.Publish = old.Publish;
        state.Upsert(entry);
    }

    /// <summary>Installs dependencies a package declares but nobody provides yet (latest version from Thunderstore).</summary>
    private async Task ResolveDependenciesAsync(Profile profile, ModsState state, SyncManifest manifest, string rootId, SyncResult result, CancellationToken ct)
    {
        var queue = new Queue<string>(new[] { rootId });
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!seen.Add(id)) continue;
            var entry = state.Find(id);
            if (entry == null) continue;
            foreach (var depText in entry.Dependencies)
            {
                if (!PackageRef.TryParse(depText, out var dep)) continue;
                if (dep.Name.StartsWith("BepInExPack", StringComparison.OrdinalIgnoreCase)) continue;
                // Manifest mods are installed by their own action; anything already present is fine.
                if (state.Find(dep.Id) != null) { queue.Enqueue(dep.Id); continue; }
                if (manifest.Mods.Any(m => string.Equals(m.Package, dep.Id, StringComparison.OrdinalIgnoreCase))) continue;
                string version;
                try
                {
                    version = await _ts.GetLatestVersionAsync(dep.Author, dep.Name, ct).ConfigureAwait(false) ?? dep.Version ?? "";
                }
                catch (HttpRequestException)
                {
                    version = dep.Version ?? "";
                }
                if (string.IsNullOrEmpty(version)) continue;
                await InstallPackageAsync(profile, state, dep with { Version = version }, null, ct).ConfigureAwait(false);
                result.DependenciesAdded.Add($"{dep.Id} {version}");
                queue.Enqueue(dep.Id);
            }
        }
    }

    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0} KB",
        _ => $"{bytes} B",
    };
}
