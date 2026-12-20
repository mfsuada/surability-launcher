using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Profiles;

namespace SurabilityLauncher.Core.Updates;

/// <summary>An own plugin from the manifest (GitHub Release, not Thunderstore) whose version or file changed.</summary>
public sealed record PluginChange(string Name, string? InstalledVersion, string ManifestVersion, bool NotInstalled = false)
{
    public string Describe() => NotInstalled
        ? $"Plugin {Name} {ManifestVersion} (belum terpasang)"
        : InstalledVersion == ManifestVersion
            ? $"Plugin {Name} {ManifestVersion} (file berubah)"
            : $"Plugin {Name} {InstalledVersion} → {ManifestVersion}";
}

/// <summary>Section a+b: the published manifest compared with the profile.</summary>
public sealed class ManifestUpdateInfo
{
    public int RemoteRevision { get; init; }
    public int ProfileRevision { get; init; }
    public string? Notes { get; init; }
    public bool FromCache { get; init; }
    /// <summary>Package and config changes, in Indonesian, one line each.</summary>
    public List<string> Changes { get; } = new();
    public List<PluginChange> PluginChanges { get; } = new();
    /// <summary>Installed by Sync earlier but no longer in the manifest. Sync leaves them alone.</summary>
    public List<string> Removed { get; } = new();
    /// <summary>Something besides configs needs a download (same rule as the Sync badge).</summary>
    public bool HasPackageChanges { get; init; }

    public bool IsBehind => RemoteRevision > ProfileRevision;
    public bool NeedsAttention => IsBehind || HasPackageChanges;
}

/// <summary>Section c: a Thunderstore package in the profile with a newer version online.</summary>
public sealed record ThunderstoreUpdate(
    string Id,
    string CurrentVersion,
    string LatestVersion,
    bool InManifest,
    string? Description,
    string PackageUrl)
{
    /// <summary>
    /// Manifest mods stay on the manifest (= server) version, an admin bumps them by updating the server and publishing
    /// a new manifest. Only mods outside the manifest may be updated by hand, one at a time.
    /// </summary>
    public bool CanUpdate => !InManifest && !Id.Contains("BepInExPack", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Cached Thunderstore lookup. <see cref="Version"/> null = package not on Thunderstore.</summary>
public sealed record TsLatest(string? Version, string? Description, string? PackageUrl, DateTimeOffset FetchedAt = default);

/// <summary>Section d: newer launcher release on GitHub.</summary>
public sealed record LauncherRelease(string Version, string PageUrl, string? ExeUrl);

/// <summary>Everything "Cek update" found, for one profile.</summary>
public sealed class UpdateReport
{
    public string ProfileName { get; init; } = "";
    /// <summary>When the Thunderstore/launcher data was fetched (older than now when it came from the cache).</summary>
    public DateTimeOffset CheckedAt { get; init; }
    public bool IsAdmin { get; init; }
    public ManifestUpdateInfo? Manifest { get; init; }
    public List<ThunderstoreUpdate> Thunderstore { get; } = new();
    public LauncherRelease? Launcher { get; init; }
    /// <summary>Thunderstore/launcher data came from the on-disk cache (younger than the TTL).</summary>
    public bool FromCache { get; init; }
    /// <summary>Short reasons for the parts that could not be checked (network errors etc.).</summary>
    public List<string> Errors { get; } = new();

    /// <summary>Number of things worth a badge (a pending manifest counts once, plugin changes included).</summary>
    public int Count => (Manifest?.NeedsAttention == true ? 1 : 0) + Thunderstore.Count + (Launcher != null ? 1 : 0);

    /// <summary>Compares the manifest with the profile (reuses <see cref="SyncPlanner"/>).</summary>
    public static ManifestUpdateInfo ComposeManifest(SyncManifest manifest, ModsState state, Profile profile, bool fromCache = false)
    {
        var plan = SyncPlanner.Plan(manifest, state, profile);
        var info = new ManifestUpdateInfo
        {
            RemoteRevision = manifest.Revision,
            ProfileRevision = state.SyncedRevision,
            Notes = string.IsNullOrWhiteSpace(manifest.Notes) ? null : manifest.Notes.Trim(),
            FromCache = fromCache,
            HasPackageChanges = plan.HasPackageChanges,
        };
        foreach (var a in plan.Actions)
        {
            switch (a.Kind)
            {
                case SyncActionKind.InstallPlugin:
                    info.PluginChanges.Add(new PluginChange(a.Id, a.FromVersion, a.ToVersion ?? "", NotInstalled: true));
                    break;
                case SyncActionKind.UpdatePlugin:
                    info.PluginChanges.Add(new PluginChange(a.Id, a.FromVersion, a.ToVersion ?? ""));
                    break;
                case SyncActionKind.EnablePlugin:
                    break; // the version did not change; Sync still re-enables it
                default:
                    info.Changes.Add(a.Describe());
                    break;
            }
        }
        foreach (var e in plan.OffManifest.Where(e => e.Source == ModSource.Manifest))
            info.Removed.Add($"{e.Id} {e.DisplayVersion}");
        return info;
    }

    /// <summary>
    /// Thunderstore packages in the profile with a newer online version. Manifest mods compare against the manifest pin
    /// (that's what the server runs), everything else against the installed version. Items installed by Sync count as
    /// manifest-managed even when only a dependency. Without a manifest (offline, first run) nothing is updatable,
    /// because there is no way to tell which mods the server pins.
    /// </summary>
    public static List<ThunderstoreUpdate> CompareThunderstore(ModsState state, SyncManifest? manifest, IReadOnlyDictionary<string, TsLatest> latest)
    {
        var pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (manifest != null)
        {
            pins[manifest.Bepinex.Package] = manifest.Bepinex.Version;
            foreach (var m in manifest.Mods) pins[m.Package] = m.Version;
        }
        var result = new List<ThunderstoreUpdate>();
        foreach (var e in state.Mods.Where(IsThunderstorePackage))
        {
            if (!latest.TryGetValue(e.Id, out var online) || online.Version == null) continue;
            // Dependencies Sync pulled in for manifest mods are managed by the manifest too.
            var pinnedInManifest = pins.TryGetValue(e.Id, out var pinned);
            var inManifest = manifest == null || pinnedInManifest || e.Source == ModSource.Manifest;
            var current = pinnedInManifest ? pinned : e.Version;
            if (!LooseVersion.IsNewer(online.Version, current)) continue;
            result.Add(new ThunderstoreUpdate(e.Id, current!, online.Version, inManifest, FirstLine(online.Description),
                online.PackageUrl ?? PackagePageUrl(e.Id)));
        }
        return result.OrderBy(u => u.InManifest ? 0 : 1).ThenBy(u => u.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool IsThunderstorePackage(ModEntry e) =>
        e.Kind is ModKind.Package or ModKind.BepInEx && PackageRef.TryParse(e.Id, out var r) && r.Version == null;

    public static string PackagePageUrl(string id)
    {
        var r = PackageRef.Parse(id);
        return $"https://thunderstore.io/c/valheim/p/{r.Author}/{r.Name}/";
    }

    private static string? FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var line = text.Trim().Split('\n')[0].Trim();
        return line.Length > 160 ? line[..157] + "…" : line;
    }
}
