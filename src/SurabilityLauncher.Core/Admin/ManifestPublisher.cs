using System.IO.Compression;
using System.Text;
using System.Text.Json;
using SurabilityLauncher.Core.Install;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Util;

namespace SurabilityLauncher.Core.Admin;

/// <summary>Manifest built from the admin's profile, plus the bytes it references.</summary>
public sealed class PublishCandidate
{
    public required SyncManifest Manifest { get; init; }
    /// <summary>Release asset file name → zip bytes.</summary>
    public Dictionary<string, byte[]> PluginZips { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Config file name (relative to BepInEx/config) → bytes.</summary>
    public Dictionary<string, byte[]> ConfigFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Warnings { get; } = new();
}

public sealed class ManifestDiff
{
    public List<string> AddedMods { get; } = new();
    public List<string> RemovedMods { get; } = new();
    public List<string> ChangedMods { get; } = new();
    public List<string> AddedPlugins { get; } = new();
    public List<string> RemovedPlugins { get; } = new();
    public List<string> ChangedPlugins { get; } = new();
    public List<string> AddedConfigs { get; } = new();
    public List<string> RemovedConfigs { get; } = new();
    public List<string> ChangedConfigs { get; } = new();
    public string? BepInExChange { get; set; }

    public bool IsEmpty =>
        AddedMods.Count + RemovedMods.Count + ChangedMods.Count +
        AddedPlugins.Count + RemovedPlugins.Count + ChangedPlugins.Count +
        AddedConfigs.Count + RemovedConfigs.Count + ChangedConfigs.Count == 0 && BepInExChange == null;

    public IEnumerable<string> Lines()
    {
        if (BepInExChange != null) yield return $"~ BepInExPack {BepInExChange}";
        foreach (var x in AddedMods) yield return $"+ mod {x}";
        foreach (var x in RemovedMods) yield return $"- mod {x}";
        foreach (var x in ChangedMods) yield return $"~ mod {x}";
        foreach (var x in AddedPlugins) yield return $"+ plugin {x}";
        foreach (var x in RemovedPlugins) yield return $"- plugin {x}";
        foreach (var x in ChangedPlugins) yield return $"~ plugin {x}";
        foreach (var x in AddedConfigs) yield return $"+ config {x}";
        foreach (var x in RemovedConfigs) yield return $"- config {x}";
        foreach (var x in ChangedConfigs) yield return $"~ config {x}";
    }

    public string Summary()
    {
        var parts = new List<string>();
        void Add(int n, string what) { if (n > 0) parts.Add($"{n} {what}"); }
        Add(AddedMods.Count + AddedPlugins.Count, "ditambah");
        Add(RemovedMods.Count + RemovedPlugins.Count, "dihapus");
        Add(ChangedMods.Count + ChangedPlugins.Count + (BepInExChange != null ? 1 : 0), "versi berubah");
        Add(AddedConfigs.Count + RemovedConfigs.Count + ChangedConfigs.Count, "config berubah");
        return parts.Count == 0 ? "tanpa perubahan isi" : string.Join(", ", parts);
    }
}

public sealed class PublishPlan
{
    public required PublishCandidate Candidate { get; init; }
    public required ManifestDiff Diff { get; init; }
    public required string ReleaseTag { get; init; }
    public required string CommitMessage { get; init; }
    /// <summary>Repo paths that will be committed to main (configs first, manifest last).</summary>
    public List<string> CommitPaths { get; } = new();
    public List<string> AssetNames { get; } = new();

    public string Describe()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Revisi baru: r{Candidate.Manifest.Revision}");
        sb.AppendLine();
        sb.AppendLine("Perubahan dibanding manifest yang sedang live:");
        if (Diff.IsEmpty) sb.AppendLine("  (tidak ada perubahan isi)");
        foreach (var l in Diff.Lines()) sb.AppendLine("  " + l);
        sb.AppendLine();
        sb.AppendLine($"Commit ke branch {AppInfo.RepoBranch} ({AppInfo.RepoOwner}/{AppInfo.RepoName}):");
        foreach (var p in CommitPaths) sb.AppendLine("  " + p);
        sb.AppendLine($"  pesan: {CommitMessage}");
        sb.AppendLine();
        sb.AppendLine($"GitHub Release {ReleaseTag} (prerelease) dengan asset:");
        if (AssetNames.Count == 0) sb.AppendLine("  (tidak ada)");
        foreach (var a in AssetNames) sb.AppendLine("  " + a);
        foreach (var w in Candidate.Warnings) sb.AppendLine("! " + w);
        return sb.ToString();
    }
}

public sealed record PublishResult(string CommitSha, string ReleaseUrl, int Revision, bool DryRun = false);

/// <summary>A manifest item whose version in the admin profile differs from the live manifest: goes out with the next publish.</summary>
/// <remarks><see cref="ManifestVersion"/> null = a dependency that a local update pulled in, new to the manifest.</remarks>
public sealed record PendingChange(string Id, string LocalVersion, string? ManifestVersion)
{
    public bool IsNew => ManifestVersion == null;

    public string Describe() => IsNew
        ? $"dependensi baru {LocalVersion} — belum dipublish"
        : $"versi lokal {LocalVersion}, manifest {ManifestVersion} — belum dipublish";
}

/// <summary>
/// Admin mode: builds the manifest from the items flagged Publish in the admin's profile, diffs it with the live manifest
/// and pushes it through <see cref="IGitHubClient"/>. Network-free except for <see cref="ExecuteAsync"/>.
/// </summary>
public static class ManifestPublisher
{
    public static readonly DateTime ZipTimestamp = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

    /// <summary>Shown before every publish.</summary>
    public const string ServerWarning = "Pastikan server sudah memakai versi yang sama; pemain dengan versi beda ditolak server.";
    /// <summary>Second, stronger confirmation when the diff is empty (default button = Batal).</summary>
    public const string EmptyDiffWarning = "Tidak ada perubahan isi — yakin publish revisi kosong?";

    /// <summary>
    /// What the next publish changes version-wise: manifest items (BepInExPack, mods, own plugins) installed in the admin
    /// profile at a newer version than the live manifest and still flagged Publish, plus installed dependencies of those
    /// mods that the manifest doesn't list yet (<see cref="BuildCandidate"/> publishes them through its dependency walk).
    /// An admin who is behind the manifest is not "pending": publishing that would downgrade everyone, Sync fixes it.
    /// </summary>
    public static List<PendingChange> PendingVersionChanges(ModsState state, SyncManifest live)
    {
        var result = new List<PendingChange>();
        void Check(ModEntry? e, string pinned)
        {
            if (e?.Version is not { Length: > 0 } local || !EffectivePublish(e, live) || SemVer.Compare(local, pinned) <= 0) return;
            result.Add(new PendingChange(e.Id, local, pinned));
        }
        var bep = state.BepInEx;
        if (bep != null && string.Equals(bep.Id, live.Bepinex.Package, StringComparison.OrdinalIgnoreCase)) Check(bep, live.Bepinex.Version);
        foreach (var m in live.Mods) Check(state.Find(m.Package) is { Kind: ModKind.Package } e ? e : null, m.Version);
        foreach (var p in live.Plugins) Check(state.Find(p.Name) is { Kind: ModKind.Plugin } e ? e : null, p.Version);

        // New dependencies, same closure rules as BuildCandidate.
        var listed = new HashSet<string>(live.Mods.Select(m => m.Package), StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<ModEntry>(state.Mods.Where(m => m.Kind == ModKind.Package && listed.Contains(m.Id) && EffectivePublish(m, live)));
        while (queue.Count > 0)
        {
            var e = queue.Dequeue();
            if (!seen.Add(e.Id) || AppInfo.IsAlwaysPrivate(e.Id)) continue;
            if (!listed.Contains(e.Id) && e.Version is { Length: > 0 } v) result.Add(new PendingChange(e.Id, v, null));
            foreach (var depText in e.Dependencies)
                if (PackageRef.TryParse(depText, out var dep) && !dep.Name.StartsWith("BepInExPack", StringComparison.OrdinalIgnoreCase) &&
                    state.Find(dep.Id) is { Kind: ModKind.Package } installed)
                    queue.Enqueue(installed);
        }
        return result.OrderBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The confirmation steps the UI must show for a plan: always the server warning, plus the empty-diff one.</summary>
    public static IReadOnlyList<string> ConfirmationWarnings(PublishPlan plan) =>
        plan.Diff.IsEmpty ? new[] { ServerWarning, EmptyDiffWarning } : new[] { ServerWarning };

    public static bool InManifest(ModEntry e, SyncManifest live) =>
        e.Kind == ModKind.BepInEx ||
        live.Mods.Any(m => string.Equals(m.Package, e.Id, StringComparison.OrdinalIgnoreCase)) ||
        live.Plugins.Any(p => string.Equals(p.Name, e.Id, StringComparison.OrdinalIgnoreCase));

    public static bool EffectivePublish(ModEntry e, SyncManifest live) =>
        !AppInfo.IsAlwaysPrivate(e.Id) && (e.Publish ?? InManifest(e, live));

    public static bool EffectiveConfigPublish(string file, ConfigState? cs, SyncManifest live) =>
        cs?.Publish ?? live.Configs.Any(c => string.Equals(c.File, file, StringComparison.OrdinalIgnoreCase));

    public static string ConfigMode(string file, ConfigState? cs, SyncManifest live) =>
        cs?.Mode ?? live.Configs.FirstOrDefault(c => string.Equals(c.File, file, StringComparison.OrdinalIgnoreCase))?.Mode ?? "force";

    public static string PluginAssetName(string name, string version) => $"{AppInfo.PluginZipAuthor}-{name}-{version}.zip";

    public static string PluginUrl(int revision, string assetName) =>
        $"https://github.com/{AppInfo.RepoOwner}/{AppInfo.RepoName}/releases/download/manifest-r{revision}/{assetName}";

    public static string ConfigUrl(string file) =>
        $"https://raw.githubusercontent.com/{AppInfo.RepoOwner}/{AppInfo.RepoName}/{AppInfo.RepoBranch}/{AppInfo.ManifestConfigRepoDir}/{file}";

    /// <summary>Config files available in the profile (relative to BepInEx/config, forward slashes).</summary>
    public static IReadOnlyList<string> ProfileConfigFiles(Profile profile) =>
        Directory.Exists(profile.ConfigDir)
            ? Directory.EnumerateFiles(profile.ConfigDir, "*.cfg", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(profile.ConfigDir, f).Replace('\\', '/'))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
            : Array.Empty<string>();

    /// <param name="livePluginZips">Verified zips of the live manifest's plugins, by plugin name; reused byte-for-byte when the installed files are unchanged.</param>
    /// <param name="askVersion">Asked for a plugin version when the profile doesn't know it; null skips the plugin.</param>
    public static PublishCandidate BuildCandidate(Profile profile, ModsState state, SyncManifest live,
        IReadOnlyDictionary<string, byte[]> livePluginZips, Func<ModEntry, string?> askVersion, DateTimeOffset now)
    {
        var revision = live.Revision + 1;
        var manifest = new SyncManifest
        {
            SchemaVersion = 1,
            Name = live.Name,
            Revision = revision,
            UpdatedAt = now.ToString("yyyy-MM-dd'T'HH:mm:sszzz"),
            Game = new GameInfo { SteamAppId = live.Game.SteamAppId, ValheimVersion = live.Game.ValheimVersion },
            Server = live.Server,
        };
        var candidate = new PublishCandidate { Manifest = manifest };

        var bep = state.BepInEx;
        manifest.Bepinex = bep != null
            ? new BepInExInfo { Package = bep.Id, Version = bep.Version ?? live.Bepinex.Version }
            : new BepInExInfo { Package = live.Bepinex.Package, Version = live.Bepinex.Version };

        // Thunderstore packages + their dependency closure.
        var mods = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<ModEntry>(state.Mods.Where(m => m.Kind == ModKind.Package && EffectivePublish(m, live)));
        while (queue.Count > 0)
        {
            var e = queue.Dequeue();
            if (mods.ContainsKey(e.Id) || AppInfo.IsAlwaysPrivate(e.Id)) continue;
            if (string.IsNullOrWhiteSpace(e.Version))
            {
                candidate.Warnings.Add($"Mod {e.Id} dilewati: versi tidak diketahui.");
                continue;
            }
            mods[e.Id] = e.Version;
            foreach (var depText in e.Dependencies)
            {
                if (!PackageRef.TryParse(depText, out var dep) || dep.Name.StartsWith("BepInExPack", StringComparison.OrdinalIgnoreCase)) continue;
                if (mods.ContainsKey(dep.Id)) continue;
                var installed = state.Find(dep.Id);
                if (installed != null && installed.Kind == ModKind.Package) queue.Enqueue(installed);
                else if (dep.Version != null)
                {
                    mods[dep.Id] = dep.Version;
                    candidate.Warnings.Add($"Dependensi {dep.Id} tidak terpasang di profil admin; dipakai versi {dep.Version}.");
                }
            }
        }
        manifest.Mods = mods.Select(kv => new ManifestMod { Package = kv.Key, Version = kv.Value, Required = true }).ToList();

        // Own plugins: Thunderstore-format zips built from the installed folder (or the live zip when unchanged).
        foreach (var e in state.Mods.Where(m => m.Kind == ModKind.Plugin && EffectivePublish(m, live)).OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase))
        {
            var version = e.Version ?? askVersion(e);
            if (string.IsNullOrWhiteSpace(version))
            {
                candidate.Warnings.Add($"Plugin {e.Id} dilewati: versi tidak diketahui.");
                continue;
            }
            var folder = e.Folders.FirstOrDefault() ?? $"BepInEx/plugins/{e.Id}";
            var dir = profile.Full(folder);
            if (!Directory.Exists(dir))
            {
                candidate.Warnings.Add($"Plugin {e.Id} dilewati: folder {folder} tidak ada.");
                continue;
            }
            var installedFiles = FolderHashes(dir);
            byte[] zip;
            if (livePluginZips.TryGetValue(e.Id, out var liveZip) &&
                live.Plugins.Any(p => string.Equals(p.Name, e.Id, StringComparison.OrdinalIgnoreCase) && p.Version == version) &&
                ZipPluginHashes(liveZip, e.Id).SequenceEqual(installedFiles))
                zip = liveZip;
            else
                zip = BuildPluginZip(e.Id, version, dir);

            var asset = PluginAssetName(e.Id, version);
            candidate.PluginZips[asset] = zip;
            manifest.Plugins.Add(new ManifestPlugin
            {
                Name = e.Id,
                Version = version,
                Url = PluginUrl(revision, asset),
                Sha256 = FileUtil.Sha256(zip),
            });
        }

        // Configs flagged Publish.
        var files = ProfileConfigFiles(profile).ToList();
        foreach (var file in files)
        {
            state.Configs.TryGetValue(file, out var cs);
            if (!EffectiveConfigPublish(file, cs, live)) continue;
            if (AppInfo.IsAlwaysPrivate(file))
            {
                candidate.Warnings.Add($"Config {file} milik plugin pribadi, tidak dipublish.");
                continue;
            }
            var bytes = File.ReadAllBytes(profile.Full($"BepInEx/config/{file}"));
            candidate.ConfigFiles[file] = bytes;
            manifest.Configs.Add(new ManifestConfig
            {
                File = file,
                Mode = ConfigMode(file, cs, live),
                Url = ConfigUrl(file),
                Sha256 = FileUtil.Sha256(bytes),
            });
        }
        foreach (var missing in live.Configs.Where(c => !files.Contains(c.File, StringComparer.OrdinalIgnoreCase)))
            candidate.Warnings.Add($"Config {missing.File} ada di manifest live tapi tidak ada di profil admin; akan dihapus dari manifest.");

        Validate(candidate);
        var diff = Diff(live, manifest);
        manifest.Notes = $"r{revision}: {diff.Summary()}";
        return candidate;
    }

    /// <summary>Hard guard: the admin-only plugins never reach the manifest (names, configs and files inside plugin zips).</summary>
    public static void Validate(SyncManifest m)
    {
        var leaked = m.Mods.Select(x => x.Package)
            .Concat(m.Plugins.Select(p => p.Name))
            .Concat(m.Configs.Select(c => c.File))
            .Where(AppInfo.IsAlwaysPrivate).ToList();
        if (leaked.Count > 0) throw new InvalidOperationException($"Plugin pribadi tidak boleh dipublish: {string.Join(", ", leaked)}");
    }

    public static void Validate(PublishCandidate c)
    {
        Validate(c.Manifest);
        foreach (var (asset, bytes) in c.PluginZips)
        {
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var bad = zip.Entries.Select(e => e.FullName).Where(AppInfo.IsAlwaysPrivate).ToList();
            if (bad.Count > 0) throw new InvalidOperationException($"{asset} berisi file plugin pribadi: {string.Join(", ", bad)}");
        }
    }

    public static ManifestDiff Diff(SyncManifest live, SyncManifest next)
    {
        var d = new ManifestDiff();
        if (!string.Equals(live.Bepinex.Package, next.Bepinex.Package, StringComparison.OrdinalIgnoreCase) || live.Bepinex.Version != next.Bepinex.Version)
            d.BepInExChange = $"{live.Bepinex.Version} → {next.Bepinex.Version}";

        var oldMods = live.Mods.ToDictionary(m => m.Package, StringComparer.OrdinalIgnoreCase);
        var newMods = next.Mods.ToDictionary(m => m.Package, StringComparer.OrdinalIgnoreCase);
        foreach (var m in next.Mods)
        {
            if (!oldMods.TryGetValue(m.Package, out var o)) d.AddedMods.Add($"{m.Package} {m.Version}");
            else if (o.Version != m.Version) d.ChangedMods.Add($"{m.Package} {o.Version} → {m.Version}");
        }
        d.RemovedMods.AddRange(live.Mods.Where(m => !newMods.ContainsKey(m.Package)).Select(m => $"{m.Package} {m.Version}"));

        var oldPlugins = live.Plugins.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var newPlugins = next.Plugins.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var p in next.Plugins)
        {
            if (!oldPlugins.TryGetValue(p.Name, out var o)) d.AddedPlugins.Add($"{p.Name} {p.Version}");
            else if (o.Version != p.Version) d.ChangedPlugins.Add($"{p.Name} {o.Version} → {p.Version}");
            else if (!string.Equals(o.Sha256, p.Sha256, StringComparison.OrdinalIgnoreCase)) d.ChangedPlugins.Add($"{p.Name} {p.Version} (isi file berubah)");
        }
        d.RemovedPlugins.AddRange(live.Plugins.Where(p => !newPlugins.ContainsKey(p.Name)).Select(p => $"{p.Name} {p.Version}"));

        var oldCfg = live.Configs.ToDictionary(c => c.File, StringComparer.OrdinalIgnoreCase);
        var newCfg = next.Configs.ToDictionary(c => c.File, StringComparer.OrdinalIgnoreCase);
        foreach (var c in next.Configs)
        {
            if (!oldCfg.TryGetValue(c.File, out var o)) d.AddedConfigs.Add($"{c.File} ({c.Mode})");
            else if (!string.Equals(o.Sha256, c.Sha256, StringComparison.OrdinalIgnoreCase)) d.ChangedConfigs.Add($"{c.File} (isi berubah)");
            else if (!string.Equals(o.Mode, c.Mode, StringComparison.OrdinalIgnoreCase)) d.ChangedConfigs.Add($"{c.File} (mode {o.Mode} → {c.Mode})");
        }
        d.RemovedConfigs.AddRange(live.Configs.Where(c => !newCfg.ContainsKey(c.File)).Select(c => c.File));
        return d;
    }

    public static PublishPlan Plan(SyncManifest live, PublishCandidate candidate)
    {
        var m = candidate.Manifest;
        var diff = Diff(live, m);
        var plan = new PublishPlan
        {
            Candidate = candidate,
            Diff = diff,
            ReleaseTag = $"manifest-r{m.Revision}",
            CommitMessage = $"manifest: r{m.Revision} — {diff.Summary()}",
        };
        var liveCfg = live.Configs.ToDictionary(c => c.File, StringComparer.OrdinalIgnoreCase);
        foreach (var c in m.Configs)
            if (!liveCfg.TryGetValue(c.File, out var o) || !string.Equals(o.Sha256, c.Sha256, StringComparison.OrdinalIgnoreCase))
                plan.CommitPaths.Add($"{AppInfo.ManifestConfigRepoDir}/{c.File}");
        plan.CommitPaths.Add(AppInfo.ManifestRepoPath);
        plan.AssetNames.AddRange(candidate.PluginZips.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
        return plan;
    }

    /// <summary>
    /// Pushes the plan: release + assets first, then configs, then the manifest (so friends never see a manifest whose files are missing).
    /// Touches nothing but <c>manifest/surability.json</c>, <c>manifest/config/*</c> and the release.
    /// </summary>
    public static async Task<PublishResult> ExecuteAsync(PublishPlan plan, IGitHubClient gh, IProgress<string>? progress, CancellationToken ct)
    {
        Validate(plan.Candidate);
        foreach (var path in plan.CommitPaths)
            if ((path != AppInfo.ManifestRepoPath && !path.StartsWith(AppInfo.ManifestConfigRepoDir + "/", StringComparison.Ordinal)) ||
                path.Contains('\\') || path.StartsWith('/') || path.Split('/').Any(seg => seg is "." or ".." or ""))
                throw new InvalidOperationException($"Path di luar manifest/: {path}");

        progress?.Report($"Release {plan.ReleaseTag}…");
        var release = await gh.GetReleaseByTagAsync(plan.ReleaseTag, ct).ConfigureAwait(false)
                      ?? await gh.CreateReleaseAsync(plan.ReleaseTag, $"Manifest r{plan.Candidate.Manifest.Revision}",
                          plan.Candidate.Manifest.Notes ?? "", prerelease: true, AppInfo.RepoBranch, ct).ConfigureAwait(false);
        foreach (var asset in plan.AssetNames)
        {
            progress?.Report($"Upload {asset}…");
            var existing = release.Assets.FirstOrDefault(a => a.Name == asset);
            if (existing != null) await gh.DeleteAssetAsync(existing.Id, ct).ConfigureAwait(false);
            await gh.UploadAssetAsync(release, asset, plan.Candidate.PluginZips[asset], ct).ConfigureAwait(false);
        }

        var commit = "";
        foreach (var path in plan.CommitPaths)
        {
            byte[] content;
            if (path == AppInfo.ManifestRepoPath)
                content = new UTF8Encoding(false).GetBytes(plan.Candidate.Manifest.ToJson().Replace("\r\n", "\n") + "\n");
            else
                content = plan.Candidate.ConfigFiles[path[(AppInfo.ManifestConfigRepoDir.Length + 1)..]];
            progress?.Report($"Commit {path}…");
            var sha = await gh.GetFileShaAsync(path, AppInfo.RepoBranch, ct).ConfigureAwait(false);
            commit = await gh.PutFileAsync(path, content, plan.CommitMessage, sha, AppInfo.RepoBranch, ct).ConfigureAwait(false);
        }
        AppLog.Info($"{(gh is DryRunGitHubClient ? "[dry-run] would have published" : "Published")} manifest r{plan.Candidate.Manifest.Revision}: commit {commit}, release {release.HtmlUrl}");
        return new PublishResult(commit, release.HtmlUrl, plan.Candidate.Manifest.Revision);
    }

    /// <summary>(relative path, sha256) of a plugin folder, with the <c>.old</c> suffix stripped, sorted.</summary>
    internal static List<(string Path, string Sha)> FolderHashes(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Select(f =>
            {
                var rel = Path.GetRelativePath(dir, f).Replace('\\', '/');
                if (rel.EndsWith(ModToggler.DisabledSuffix, StringComparison.OrdinalIgnoreCase)) rel = rel[..^ModToggler.DisabledSuffix.Length];
                return (rel, FileUtil.Sha256OfFile(f));
            })
            .Where(x => !ZipLayout.IsSkippedForLocal(x.rel))
            .OrderBy(x => x.rel, StringComparer.Ordinal)
            .ToList();

    internal static List<(string Path, string Sha)> ZipPluginHashes(byte[] zipBytes, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        var prefix = $"plugins/{name}/";
        var list = new List<(string, string)>();
        foreach (var e in zip.Entries)
        {
            var n = ZipLayout.NormalizeEntry(e.FullName);
            if (!n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || n.EndsWith('/')) continue;
            var rel = n[prefix.Length..];
            if (ZipLayout.IsSkippedForLocal(rel)) continue;
            using var s = e.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            list.Add((rel, FileUtil.Sha256(ms.ToArray())));
        }
        return list.OrderBy(x => x.Item1, StringComparer.Ordinal).ToList();
    }

    /// <summary>Deterministic Thunderstore-format zip: manifest.json, icon.png, README.md, plugins/&lt;Name&gt;/…</summary>
    public static byte[] BuildPluginZip(string name, string version, string pluginDir)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string entryName, byte[] data)
            {
                var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                entry.LastWriteTime = ZipTimestamp;
                using var s = entry.Open();
                s.Write(data);
            }

            var manifest = new
            {
                name,
                version_number = version,
                website_url = AppInfo.RepoUrl,
                description = $"{name} (Surability)",
                dependencies = Array.Empty<string>(),
            };
            Add("manifest.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true })));
            Add("icon.png", PlaceholderIcon);
            Add("README.md", Encoding.UTF8.GetBytes($"# {name}\n\nPlugin Surability {version}.\n"));
            foreach (var f in Directory.EnumerateFiles(pluginDir, "*", SearchOption.AllDirectories)
                         .OrderBy(f => Path.GetRelativePath(pluginDir, f).Replace('\\', '/'), StringComparer.Ordinal))
            {
                var rel = Path.GetRelativePath(pluginDir, f).Replace('\\', '/');
                if (rel.EndsWith(ModToggler.DisabledSuffix, StringComparison.OrdinalIgnoreCase)) rel = rel[..^ModToggler.DisabledSuffix.Length];
                if (ZipLayout.IsSkippedForLocal(rel)) continue;
                Add($"plugins/{name}/{rel}", File.ReadAllBytes(f));
            }
        }
        return ms.ToArray();
    }

    /// <summary>1x1 transparent PNG; the launcher ignores icons, Thunderstore-format just expects the file.</summary>
    private static readonly byte[] PlaceholderIcon = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
}
