using System.Text.Json;
using SurabilityLauncher.Core.Util;

namespace SurabilityLauncher.Core.Manifest;

/// <summary>Published manifest, schema v1 (see docs/manifest.md).</summary>
public sealed class SyncManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string Name { get; set; } = AppInfo.DefaultProfileName;
    public int Revision { get; set; }
    public string? UpdatedAt { get; set; }
    public string? Notes { get; set; }
    public GameInfo Game { get; set; } = new();
    public BepInExInfo Bepinex { get; set; } = new();
    public List<ManifestMod> Mods { get; set; } = new();
    public List<ManifestPlugin> Plugins { get; set; } = new();
    public List<ManifestConfig> Configs { get; set; } = new();
    public ServerInfo? Server { get; set; }

    public static SyncManifest Parse(string json)
    {
        var m = JsonSerializer.Deserialize<SyncManifest>(JsonUtil.SanitizeControlChars(json), JsonUtil.Options)
                ?? throw new InvalidDataException("Manifest kosong.");
        if (m.SchemaVersion > 1)
            throw new InvalidDataException($"Manifest schema v{m.SchemaVersion} butuh versi launcher yang lebih baru.");
        foreach (var p in m.Plugins)
            if (!FileUtil.IsSha256Hex(p.Sha256) || string.IsNullOrWhiteSpace(p.Name))
                throw new InvalidDataException($"Plugin '{p.Name}' di manifest tidak punya sha256 yang valid.");
        foreach (var c in m.Configs)
            if (!FileUtil.IsSha256Hex(c.Sha256) || string.IsNullOrWhiteSpace(c.File))
                throw new InvalidDataException($"Config '{c.File}' di manifest tidak punya sha256 yang valid.");
        return m;
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonUtil.Options);
}

public sealed class GameInfo
{
    public int SteamAppId { get; set; } = AppInfo.ValheimAppId;
    public string? ValheimVersion { get; set; }
}

public sealed class BepInExInfo
{
    public string Package { get; set; } = "denikson-BepInExPack_Valheim";
    public string Version { get; set; } = "5.4.2360";
}

public sealed class ManifestMod
{
    /// <summary><c>Author-Name</c>.</summary>
    public string Package { get; set; } = "";
    public string Version { get; set; } = "";
    public bool Required { get; set; } = true;
}

public sealed class ManifestPlugin
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
}

public sealed class ManifestConfig
{
    /// <summary>File name inside <c>BepInEx/config</c> (may contain sub folders with '/').</summary>
    public string File { get; set; } = "";
    /// <summary><c>force</c> = overwrite on every Sync, <c>default</c> = copy only when absent.</summary>
    public string Mode { get; set; } = "force";
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";

    public bool IsForce => !string.Equals(Mode, "default", StringComparison.OrdinalIgnoreCase);
}

public sealed class ServerInfo
{
    public string? Label { get; set; }
    public string? Address { get; set; }
}
