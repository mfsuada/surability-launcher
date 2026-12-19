using System.IO.Compression;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Util;

namespace SurabilityLauncher.Core.Install;

/// <summary>Extracts packages and plugins into a profile. Never writes outside the profile root.</summary>
public static class PackageInstaller
{
    /// <summary>Installs a Thunderstore package zip into <c>BepInEx/plugins/Author-Name</c> (r2modman layout).</summary>
    public static ModEntry InstallThunderstoreZip(Profile profile, string zipPath, PackageRef pkg, ModSource source)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var manifest = PackageManifest.FromZip(zip);
        var targets = ZipLayout.MapThunderstore(zip.Entries.Select(e => e.FullName), pkg.Id, keepMeta: true);
        var owned = ZipLayout.OwnedFolders(targets);
        ValidateTargets(profile, targets);
        foreach (var folder in owned) FileUtil.DeleteDirectoryIfExists(profile.Full(folder));
        Extract(profile, zip, targets);
        return new ModEntry
        {
            Id = pkg.Id,
            Author = pkg.Author,
            Name = pkg.Name,
            Version = pkg.Version ?? manifest?.VersionNumber,
            Enabled = true,
            Source = source,
            Kind = ModKind.Package,
            Folders = owned.ToList(),
            Dependencies = manifest?.Dependencies ?? new List<string>(),
            InstalledAt = DateTimeOffset.Now,
        };
    }

    /// <summary>Installs the BepInExPack into the profile root (core, doorstop files, winhttp.dll …).</summary>
    public static ModEntry InstallBepInExPack(Profile profile, string zipPath, PackageRef pkg)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var targets = ZipLayout.MapBepInExPack(zip.Entries.Select(e => e.FullName));
        ValidateTargets(profile, targets);
        // BepInEx's own config (BepInEx.cfg) may have been tuned by the user, keep it.
        Extract(profile, zip, targets);
        return new ModEntry
        {
            Id = pkg.Id,
            Author = pkg.Author,
            Name = pkg.Name,
            Version = pkg.Version,
            Enabled = true,
            Source = ModSource.Manifest,
            Kind = ModKind.BepInEx,
            InstalledAt = DateTimeOffset.Now,
        };
    }

    /// <summary>Installs a user-supplied .zip or .dll. Returns one entry per plugin folder created.</summary>
    public static IReadOnlyList<ModEntry> InstallLocalFile(Profile profile, string filePath, ModSource source = ModSource.Local, string? sha256 = null)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".dll")
        {
            var layout = ZipLayout.ForDll(filePath);
            var group = layout.Groups[0];
            var folder = $"BepInEx/plugins/{group.FolderName}";
            FileUtil.DeleteDirectoryIfExists(profile.Full(folder));
            var target = profile.Full(group.Files[0].Target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(filePath, target, overwrite: true);
            return new[] { LocalEntry(group.FolderName, null, source, new List<string> { folder }, sha256) };
        }
        if (ext != ".zip") throw new InvalidDataException("Hanya file .zip atau .dll yang bisa dipasang.");

        using var zip = ZipFile.OpenRead(filePath);
        var manifest = PackageManifest.FromZip(zip);
        var detected = ZipLayout.DetectLocal(zip.Entries.Select(e => e.FullName), Path.GetFileNameWithoutExtension(filePath), manifest?.Name);
        var result = new List<ModEntry>();
        foreach (var group in detected.Groups) ValidateTargets(profile, group.Files);
        foreach (var group in detected.Groups)
        {
            var owned = ZipLayout.OwnedFolders(group.Files);
            foreach (var f in owned) FileUtil.DeleteDirectoryIfExists(profile.Full(f));
            Extract(profile, zip, group.Files);
            var version = detected.Kind == LocalLayoutKind.Thunderstore ? manifest?.VersionNumber : null;
            var entry = LocalEntry(group.FolderName, version, source, owned.ToList(), sha256);
            if (detected.Kind == LocalLayoutKind.Thunderstore && manifest != null) entry.Dependencies = manifest.Dependencies;
            result.Add(entry);
        }
        return result;
    }

    private static ModEntry LocalEntry(string name, string? version, ModSource source, List<string> folders, string? sha) => new()
    {
        Id = name,
        Name = name,
        Version = version,
        Enabled = true,
        Source = source,
        Kind = ModKind.Plugin,
        Folders = folders,
        Sha256 = sha,
        InstalledAt = DateTimeOffset.Now,
    };

    /// <summary>Deletes the folders an item owns. Config files are left in place.</summary>
    public static void Uninstall(Profile profile, ModEntry entry)
    {
        if (entry.Kind == ModKind.BepInEx) throw new InvalidOperationException("BepInExPack tidak bisa dihapus dari sini.");
        foreach (var folder in entry.Folders)
            FileUtil.DeleteDirectoryIfExists(profile.Full(folder));
    }

    /// <summary>Throws before anything is deleted if any target is unsafe.</summary>
    private static void ValidateTargets(Profile profile, IEnumerable<InstallTarget> targets)
    {
        foreach (var t in targets) profile.Full(t.Target);
    }

    private static void Extract(Profile profile, ZipArchive zip, IEnumerable<InstallTarget> targets)
    {
        var byName = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var e in zip.Entries) byName.TryAdd(e.FullName, e);
        foreach (var t in targets)
        {
            var dest = profile.Full(t.Target);
            var isConfig = t.Target.StartsWith("BepInEx/config/", StringComparison.OrdinalIgnoreCase);
            if (isConfig && File.Exists(dest)) continue; // package defaults never clobber the user's config
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            byName[t.Entry].ExtractToFile(dest, overwrite: true);
        }
    }

    /// <summary>
    /// Copies <c>winhttp.dll</c> and <c>doorstop_config.ini</c> from the profile into the game folder only when they are missing.
    /// Nothing else in the game folder is ever touched.
    /// </summary>
    public static IReadOnlyList<string> EnsureDoorstopInGame(Profile profile, string gameDir)
    {
        var copied = new List<string>();
        if (!Directory.Exists(gameDir)) return copied;
        foreach (var name in new[] { "winhttp.dll", "doorstop_config.ini" })
        {
            var src = Path.Combine(profile.Root, name);
            var dst = Path.Combine(gameDir, name);
            if (File.Exists(dst) || !File.Exists(src)) continue;
            File.Copy(src, dst);
            copied.Add(name);
            AppLog.Info($"Copied {name} into the game folder (it was missing).");
        }
        return copied;
    }
}
