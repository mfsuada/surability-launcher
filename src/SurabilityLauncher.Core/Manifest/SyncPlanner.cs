using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Util;

namespace SurabilityLauncher.Core.Manifest;

public enum SyncActionKind
{
    InstallBepInEx,
    InstallMod,
    UpdateMod,
    EnableMod,
    InstallPlugin,
    UpdatePlugin,
    EnablePlugin,
    CreateConfig,
    OverwriteConfig,
}

public sealed record SyncAction(SyncActionKind Kind, string Id, string? FromVersion, string? ToVersion)
{
    public ManifestMod? Mod { get; init; }
    public ManifestPlugin? Plugin { get; init; }
    public ManifestConfig? Config { get; init; }

    public string Describe() => Kind switch
    {
        SyncActionKind.InstallBepInEx => $"Pasang BepInExPack {ToVersion}",
        SyncActionKind.InstallMod => $"Pasang {Id} {ToVersion}",
        SyncActionKind.UpdateMod => $"Update {Id} {FromVersion} → {ToVersion}",
        SyncActionKind.EnableMod => $"Aktifkan {Id}",
        SyncActionKind.InstallPlugin => $"Pasang plugin {Id} {ToVersion}",
        SyncActionKind.UpdatePlugin => FromVersion == ToVersion
            ? $"Perbarui plugin {Id} {ToVersion} (file berubah)"
            : $"Update plugin {Id} {FromVersion} → {ToVersion}",
        SyncActionKind.EnablePlugin => $"Aktifkan plugin {Id}",
        SyncActionKind.CreateConfig => $"Buat config {Id}",
        SyncActionKind.OverwriteConfig => $"Timpa config {Id} (mode force)",
        _ => Id,
    };
}

public sealed class SyncPlan
{
    public int ManifestRevision { get; init; }
    public int SyncedRevision { get; init; }
    public List<SyncAction> Actions { get; } = new();
    /// <summary>Installed items that are not in the manifest. Sync never removes or disables them.</summary>
    public List<ModEntry> OffManifest { get; } = new();
    public List<string> UpToDate { get; } = new();

    public bool HasChanges => Actions.Count > 0;
    public bool RevisionAhead => ManifestRevision > SyncedRevision;

    /// <summary>Actions that need a download or install (config-only overwrites don't count).</summary>
    public bool HasPackageChanges => Actions.Any(a => a.Kind is not (SyncActionKind.OverwriteConfig or SyncActionKind.CreateConfig));
}

/// <summary>Compares a profile with the manifest and lists what Sync would do. Pure apart from reading the profile folder.</summary>
public static class SyncPlanner
{
    public static SyncPlan Plan(SyncManifest manifest, ModsState state, Profile profile)
    {
        var plan = new SyncPlan { ManifestRevision = manifest.Revision, SyncedRevision = state.SyncedRevision };

        var bep = state.BepInEx;
        if (bep == null || !profile.HasBepInEx || SemVer.Compare(bep.Version, manifest.Bepinex.Version) != 0)
            plan.Actions.Add(new SyncAction(SyncActionKind.InstallBepInEx, manifest.Bepinex.Package, bep?.Version, manifest.Bepinex.Version));
        else
            plan.UpToDate.Add($"{manifest.Bepinex.Package} {bep.Version}");

        foreach (var mod in manifest.Mods)
        {
            var entry = state.Find(mod.Package);
            if (entry == null || !FoldersPresent(profile, entry))
                plan.Actions.Add(new SyncAction(SyncActionKind.InstallMod, mod.Package, entry?.Version, mod.Version) { Mod = mod });
            else if (SemVer.Compare(entry.Version, mod.Version) != 0)
                plan.Actions.Add(new SyncAction(SyncActionKind.UpdateMod, mod.Package, entry.Version, mod.Version) { Mod = mod });
            else if (!entry.Enabled)
                plan.Actions.Add(new SyncAction(SyncActionKind.EnableMod, mod.Package, entry.Version, mod.Version) { Mod = mod });
            else
                plan.UpToDate.Add($"{mod.Package} {mod.Version}");
        }

        foreach (var plugin in manifest.Plugins)
        {
            var entry = state.Find(plugin.Name);
            if (entry == null || !FoldersPresent(profile, entry))
                plan.Actions.Add(new SyncAction(SyncActionKind.InstallPlugin, plugin.Name, entry?.Version, plugin.Version) { Plugin = plugin });
            else if (SemVer.Compare(entry.Version, plugin.Version) != 0 ||
                     (entry.Sha256 != null && !string.Equals(entry.Sha256, plugin.Sha256, StringComparison.OrdinalIgnoreCase)))
                plan.Actions.Add(new SyncAction(SyncActionKind.UpdatePlugin, plugin.Name, entry.Version, plugin.Version) { Plugin = plugin });
            else if (!entry.Enabled)
                plan.Actions.Add(new SyncAction(SyncActionKind.EnablePlugin, plugin.Name, entry.Version, plugin.Version) { Plugin = plugin });
            else
                plan.UpToDate.Add($"{plugin.Name} {plugin.Version}");
        }

        foreach (var cfg in manifest.Configs)
        {
            var path = profile.Full($"BepInEx/config/{cfg.File}");
            if (!File.Exists(path))
                plan.Actions.Add(new SyncAction(SyncActionKind.CreateConfig, cfg.File, null, null) { Config = cfg });
            else if (cfg.IsForce && !string.Equals(FileUtil.Sha256OfFile(path), cfg.Sha256, StringComparison.OrdinalIgnoreCase))
                plan.Actions.Add(new SyncAction(SyncActionKind.OverwriteConfig, cfg.File, null, null) { Config = cfg });
            else
                plan.UpToDate.Add($"config {cfg.File}");
        }

        plan.OffManifest.AddRange(OffManifest(manifest, state));
        return plan;
    }

    /// <summary>
    /// Items not in the manifest. Dependencies that Sync pulled in for manifest mods are not "off manifest".
    /// </summary>
    public static IEnumerable<ModEntry> OffManifest(SyncManifest manifest, ModsState state)
    {
        var inManifest = new HashSet<string>(manifest.Mods.Select(m => m.Package), StringComparer.OrdinalIgnoreCase);
        inManifest.UnionWith(manifest.Plugins.Select(p => p.Name));
        var requiredByManifest = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in state.Mods.Where(m => inManifest.Contains(m.Id)))
            foreach (var dep in e.Dependencies)
                if (PackageRef.TryParse(dep, out var d)) requiredByManifest.Add(d.Id);

        return state.Mods.Where(m =>
            m.Kind != ModKind.BepInEx &&
            !inManifest.Contains(m.Id) &&
            !(m.Source == ModSource.Manifest && requiredByManifest.Contains(m.Id)));
    }

    private static bool FoldersPresent(Profile profile, ModEntry entry) =>
        entry.Folders.Count == 0 || entry.Folders.All(f => Directory.Exists(profile.Full(f)));
}
