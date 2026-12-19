using System.Text.Json;
using System.Text.Json.Serialization;
using SurabilityLauncher.Core.Util;

namespace SurabilityLauncher.Core.Profiles;

/// <summary>Where an installed item came from.</summary>
public enum ModSource
{
    /// <summary>Installed by Sync from the published manifest (incl. resolved dependencies).</summary>
    Manifest,
    /// <summary>Installed by the user from Thunderstore (search / import).</summary>
    Thunderstore,
    /// <summary>Installed by the user from a local zip/dll.</summary>
    Local,
}

public enum ModKind
{
    /// <summary>Thunderstore package, folder <c>BepInEx/plugins/Author-Name</c>.</summary>
    Package,
    /// <summary>Own plugin / local install, folder <c>BepInEx/plugins/Name</c>.</summary>
    Plugin,
    /// <summary>The BepInExPack itself (files in the profile root).</summary>
    BepInEx,
}

public sealed class ModEntry
{
    /// <summary><c>Author-Name</c> for packages, folder name for plugins.</summary>
    public string Id { get; set; } = "";
    public string? Author { get; set; }
    public string Name { get; set; } = "";
    public string? Version { get; set; }
    public bool Enabled { get; set; } = true;
    public ModSource Source { get; set; }
    public ModKind Kind { get; set; }
    /// <summary>Profile-relative folders owned by this item (forward slashes).</summary>
    public List<string> Folders { get; set; } = new();
    /// <summary>Dependencies as <c>Author-Name-ver</c>, from the package's manifest.json.</summary>
    public List<string> Dependencies { get; set; } = new();
    /// <summary>sha256 of the zip this item was installed from (plugins).</summary>
    public string? Sha256 { get; set; }
    /// <summary>Admin mode: null = default (publish if in the live manifest).</summary>
    public bool? Publish { get; set; }
    public DateTimeOffset? InstalledAt { get; set; }

    [JsonIgnore]
    public string DisplayVersion => Version ?? "?";
}

public sealed class ConfigState
{
    /// <summary>Admin mode: null = default (publish if in the live manifest).</summary>
    public bool? Publish { get; set; }
    public string? Mode { get; set; }
    /// <summary>True once a <c>.bak-*</c> copy was made before the first forced overwrite.</summary>
    public bool BackedUp { get; set; }
}

/// <summary>The per-profile state file <c>mods.json</c>.</summary>
public sealed class ModsState
{
    public int SchemaVersion { get; set; } = 1;
    public int SyncedRevision { get; set; }
    public DateTimeOffset? SyncedAt { get; set; }
    public List<ModEntry> Mods { get; set; } = new();
    public Dictionary<string, ConfigState> Configs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public ModEntry? Find(string id) =>
        Mods.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    public ModEntry? BepInEx => Mods.FirstOrDefault(m => m.Kind == ModKind.BepInEx);

    public void Upsert(ModEntry entry)
    {
        var idx = Mods.FindIndex(m => string.Equals(m.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) Mods[idx] = entry; else Mods.Add(entry);
    }

    public bool Remove(string id) =>
        Mods.RemoveAll(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;

    public ConfigState Config(string file)
    {
        if (!Configs.TryGetValue(file, out var c))
        {
            c = new ConfigState();
            Configs[file] = c;
        }
        return c;
    }

    public static ModsState Load(string file)
    {
        if (!File.Exists(file)) return new ModsState();
        ModsState s;
        try
        {
            s = JsonSerializer.Deserialize<ModsState>(File.ReadAllText(file), JsonUtil.Options) ?? new ModsState();
        }
        catch (JsonException ex)
        {
            var bad = $"{file}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
            try { File.Move(file, bad); }
            catch (IOException) { bad = "(could not move: file locked)"; }
            AppLog.Error($"mods.json corrupt, moved to {bad}: {ex.Message}");
            return new ModsState();
        }
        s.Configs = new Dictionary<string, ConfigState>(s.Configs, StringComparer.OrdinalIgnoreCase);
        return s;
    }

    public void Save(string file) => FileUtil.WriteAllTextAtomic(file, JsonSerializer.Serialize(this, JsonUtil.Options));
}
