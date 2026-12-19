using System.IO.Compression;
using SurabilityLauncher.Core.Install;
using SurabilityLauncher.Core.Logs;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Thunderstore;
using SurabilityLauncher.Core.Util;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SurabilityLauncher.Core.Import;

public sealed record R2ModRef(string Name, string Version, bool Enabled, IReadOnlyList<string> Dependencies);

public sealed class ImportResult
{
    public string? ProfileName { get; set; }
    public List<string> Installed { get; } = new();
    public List<string> Failed { get; } = new();
    public List<string> LocalPlugins { get; } = new();
}

/// <summary>Imports r2modman profiles: <c>.r2z</c> exports and profile folders (read-only on the source).</summary>
public static class R2Import
{
    private sealed class YamlVersion
    {
        public int Major { get; set; }
        public int Minor { get; set; }
        public int Patch { get; set; }
        public override string ToString() => $"{Major}.{Minor}.{Patch}";
    }

    private sealed class YamlExportMod
    {
        public string Name { get; set; } = "";
        public YamlVersion? Version { get; set; }
        public bool Enabled { get; set; } = true;
    }

    private sealed class YamlExport
    {
        public string? ProfileName { get; set; }
        public List<YamlExportMod> Mods { get; set; } = new();
    }

    private sealed class YamlModsYmlEntry
    {
        public string Name { get; set; } = "";
        public YamlVersion? VersionNumber { get; set; }
        public bool Enabled { get; set; } = true;
        public List<string>? Dependencies { get; set; }
    }

    private static IDeserializer Yaml() => new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    /// <summary>Parses <c>export.r2x</c> (inside a .r2z).</summary>
    public static (string? ProfileName, IReadOnlyList<R2ModRef> Mods) ParseExport(string yaml)
    {
        var export = Yaml().Deserialize<YamlExport>(yaml) ?? new YamlExport();
        return (export.ProfileName, export.Mods
            .Where(m => !string.IsNullOrWhiteSpace(m.Name))
            .Select(m => new R2ModRef(m.Name, m.Version?.ToString() ?? "0.0.0", m.Enabled, Array.Empty<string>()))
            .ToList());
    }

    /// <summary>Parses an r2modman profile's <c>mods.yml</c>.</summary>
    public static IReadOnlyList<R2ModRef> ParseModsYml(string yaml)
    {
        var list = Yaml().Deserialize<List<YamlModsYmlEntry>>(yaml) ?? new List<YamlModsYmlEntry>();
        return list
            .Where(m => !string.IsNullOrWhiteSpace(m.Name))
            .Select(m => new R2ModRef(m.Name, m.VersionNumber?.ToString() ?? "0.0.0", m.Enabled, m.Dependencies ?? new List<string>()))
            .ToList();
    }

    /// <summary>Imports a .r2z: downloads every listed package at its version and copies <c>config/</c>.</summary>
    public static async Task<ImportResult> ImportR2zAsync(string r2zPath, Profile target, IThunderstoreClient ts,
        IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        var result = new ImportResult();
        target.EnsureCreated();
        var state = target.LoadState();
        IReadOnlyList<R2ModRef> mods;
        using (var zip = ZipFile.OpenRead(r2zPath))
        {
            var exportEntry = zip.Entries.FirstOrDefault(e => ZipLayout.NormalizeEntry(e.FullName).Equals("export.r2x", StringComparison.OrdinalIgnoreCase))
                              ?? throw new InvalidDataException("File .r2z tidak berisi export.r2x.");
            using (var reader = new StreamReader(exportEntry.Open()))
            {
                var parsed = ParseExport(await reader.ReadToEndAsync(ct).ConfigureAwait(false));
                result.ProfileName = parsed.ProfileName;
                mods = parsed.Mods;
            }
            foreach (var e in zip.Entries)
            {
                var n = ZipLayout.NormalizeEntry(e.FullName);
                if (!n.StartsWith("config/", StringComparison.OrdinalIgnoreCase) || n.EndsWith('/')) continue;
                var dest = target.Full($"BepInEx/{n}");
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                e.ExtractToFile(dest, overwrite: true);
            }
        }

        var step = 0;
        foreach (var mod in mods)
        {
            ct.ThrowIfCancellationRequested();
            step++;
            progress?.Report(new SyncProgress(step, mods.Count, $"Pasang {mod.Name} {mod.Version}"));
            try
            {
                var pkg = PackageRef.Parse($"{mod.Name}-{mod.Version}");
                var zip = await ts.GetPackageZipAsync(pkg, null, ct).ConfigureAwait(false);
                ModEntry entry;
                if (pkg.Name.StartsWith("BepInExPack", StringComparison.OrdinalIgnoreCase))
                {
                    entry = PackageInstaller.InstallBepInExPack(target, zip, pkg);
                    state.Mods.RemoveAll(m => m.Kind == ModKind.BepInEx);
                }
                else
                {
                    var old = state.Find(pkg.Id);
                    if (old != null) PackageInstaller.Uninstall(target, old);
                    entry = PackageInstaller.InstallThunderstoreZip(target, zip, pkg, ModSource.Thunderstore);
                    if (!mod.Enabled) ModToggler.SetEnabled(target, entry, false);
                }
                state.Upsert(entry);
                result.Installed.Add(pkg.FullName);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result.Failed.Add($"{mod.Name} {mod.Version}: {ex.Message}");
                AppLog.Error($"Import {mod.Name} failed", ex);
            }
            target.SaveState(state);
        }
        target.SaveState(state);
        return result;
    }

    /// <summary>Bytes needed to import a profile folder (BepInEx + doorstop files).</summary>
    public static long FolderImportSize(string r2ProfileDir) =>
        FileUtil.DirectorySize(Path.Combine(r2ProfileDir, "BepInEx")) +
        FileUtil.DirectorySize(Path.Combine(r2ProfileDir, "doorstop_libs")) +
        RootFiles(r2ProfileDir).Sum(f => new FileInfo(f).Length);

    private static IEnumerable<string> RootFiles(string dir) =>
        new[] { "winhttp.dll", "doorstop_config.ini" }.Select(f => Path.Combine(dir, f)).Where(File.Exists);

    /// <summary>
    /// Copies an r2modman profile folder into <paramref name="target"/> and builds <c>mods.json</c> from <c>mods.yml</c>.
    /// The source folder is only read.
    /// </summary>
    public static ImportResult ImportFolder(string r2ProfileDir, Profile target, IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        var modsYml = Path.Combine(r2ProfileDir, "mods.yml");
        if (!File.Exists(modsYml)) throw new FileNotFoundException("Folder ini bukan profil r2modman (mods.yml tidak ada).", modsYml);
        if (Path.GetFullPath(r2ProfileDir).TrimEnd(Path.DirectorySeparatorChar)
            .Equals(target.Root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Folder sumber dan tujuan sama.");

        var need = FolderImportSize(r2ProfileDir);
        var targetRoot = Path.GetPathRoot(target.Root);
        if (!string.IsNullOrEmpty(targetRoot))
        {
            var free = new DriveInfo(targetRoot).AvailableFreeSpace;
            if (free < need + 512L * 1024 * 1024)
                throw new IOException($"Ruang disk kurang: butuh {SyncExecutor.FormatBytes(need)}, tersedia {SyncExecutor.FormatBytes(free)}.");
        }

        var result = new ImportResult { ProfileName = Path.GetFileName(r2ProfileDir.TrimEnd('/', '\\')) };
        long copied = 0;
        void OnBytes(long b)
        {
            copied += b;
            progress?.Report(new SyncProgress(0, 0, $"Menyalin {SyncExecutor.FormatBytes(copied)} / {SyncExecutor.FormatBytes(need)}",
                need > 0 ? (double)copied / need : null));
        }

        Directory.CreateDirectory(target.Root);
        FileUtil.CopyDirectory(Path.Combine(r2ProfileDir, "BepInEx"), target.BepInExDir, OnBytes, ct);
        var doorstopLibs = Path.Combine(r2ProfileDir, "doorstop_libs");
        if (Directory.Exists(doorstopLibs)) FileUtil.CopyDirectory(doorstopLibs, Path.Combine(target.Root, "doorstop_libs"), OnBytes, ct);
        foreach (var f in RootFiles(r2ProfileDir))
        {
            File.Copy(f, Path.Combine(target.Root, Path.GetFileName(f)), overwrite: true);
            OnBytes(new FileInfo(f).Length);
        }
        target.EnsureCreated();

        var state = BuildStateFromModsYml(target, File.ReadAllText(modsYml), result);
        target.SaveState(state);
        return result;
    }

    /// <summary>Builds launcher state from mods.yml plus any plugin folder mods.yml doesn't know (hand-installed plugins).</summary>
    internal static ModsState BuildStateFromModsYml(Profile target, string modsYmlText, ImportResult result)
    {
        var state = new ModsState();
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in ParseModsYml(modsYmlText))
        {
            if (!PackageRef.TryParse(mod.Name, out var pkg)) continue;
            if (pkg.Name.StartsWith("BepInExPack", StringComparison.OrdinalIgnoreCase))
            {
                state.Mods.Add(new ModEntry
                {
                    Id = pkg.Id, Author = pkg.Author, Name = pkg.Name, Version = mod.Version,
                    Kind = ModKind.BepInEx, Source = ModSource.Thunderstore, Enabled = true,
                });
                continue;
            }
            var folders = new[] { "plugins", "patchers", "core", "monomod" }
                .Select(r => $"BepInEx/{r}/{pkg.Id}")
                .Where(f => Directory.Exists(target.Full(f)))
                .ToList();
            claimed.Add(pkg.Id);
            state.Mods.Add(new ModEntry
            {
                Id = pkg.Id, Author = pkg.Author, Name = pkg.Name, Version = mod.Version,
                Enabled = mod.Enabled, Kind = ModKind.Package, Source = ModSource.Thunderstore,
                Folders = folders, Dependencies = mod.Dependencies.ToList(), InstalledAt = DateTimeOffset.Now,
            });
            result.Installed.Add($"{pkg.Id} {mod.Version}");
        }

        if (Directory.Exists(target.PluginsDir))
        {
            foreach (var dir in Directory.GetDirectories(target.PluginsDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(dir);
                if (claimed.Contains(name)) continue;
                var version = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                    .Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll.old", StringComparison.OrdinalIgnoreCase))
                    .SelectMany(PluginInspector.ReadPlugins)
                    .Select(p => p.Version)
                    .FirstOrDefault();
                state.Mods.Add(new ModEntry
                {
                    Id = name, Name = name, Version = version, Enabled = !ModToggler.LooksDisabled(dir),
                    Kind = ModKind.Plugin, Source = ModSource.Local, Folders = new List<string> { $"BepInEx/plugins/{name}" },
                    InstalledAt = DateTimeOffset.Now,
                });
                result.LocalPlugins.Add(name);
            }
        }
        return state;
    }
}
