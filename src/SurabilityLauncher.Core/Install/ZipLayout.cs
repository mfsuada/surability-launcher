namespace SurabilityLauncher.Core.Install;

/// <summary>One file to extract: zip entry name → profile-relative target path (forward slashes).</summary>
public sealed record InstallTarget(string Entry, string Target);

/// <summary>A set of files that becomes one mod folder <c>BepInEx/plugins/&lt;FolderName&gt;</c>.</summary>
public sealed record InstallGroup(string FolderName, IReadOnlyList<InstallTarget> Files);

public enum LocalLayoutKind
{
    /// <summary>Thunderstore package layout (manifest.json, plugins/, config/, patchers/ …).</summary>
    Thunderstore,
    /// <summary>One or more top-level folders that hold dlls (<c>Name/Name.dll</c>), maybe plus loose dlls.</summary>
    Folders,
    /// <summary>Only loose dlls at the top level.</summary>
    LooseDlls,
    /// <summary>A bare .dll file (not a zip).</summary>
    SingleDll,
}

public sealed record LocalLayout(LocalLayoutKind Kind, IReadOnlyList<InstallGroup> Groups);

/// <summary>
/// Pure functions that decide where each zip entry goes. Follows r2modman's BepInEx conventions:
/// <c>plugins/</c>, <c>patchers/</c>, <c>core/</c>, <c>monomod/</c> go into a per-package subfolder, <c>config/</c> is flat,
/// everything else lands in the package's plugins folder.
/// </summary>
public static class ZipLayout
{
    private static readonly string[] SubdirRoots = { "plugins", "patchers", "core", "monomod" };
    private static readonly string[] ThunderstoreRoots = { "plugins", "patchers", "core", "monomod", "config", "bepinex" };
    private static readonly string[] MetaFiles = { "manifest.json", "icon.png", "readme.md", "changelog.md" };

    public static string NormalizeEntry(string name)
    {
        var n = name.Replace('\\', '/');
        while (n.StartsWith("./", StringComparison.Ordinal)) n = n[2..];
        return n.TrimStart('/');
    }

    private static bool IsDirectoryEntry(string normalized) => normalized.Length == 0 || normalized.EndsWith('/');

    /// <summary>Files a local install never copies: debug symbols and package metadata.</summary>
    public static bool IsSkippedForLocal(string normalized)
    {
        var file = normalized[(normalized.LastIndexOf('/') + 1)..];
        if (file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) return true;
        if (file.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)) return true;
        if (file.Equals("icon.png", StringComparison.OrdinalIgnoreCase)) return true;
        if (file.StartsWith("README", StringComparison.OrdinalIgnoreCase)) return true;
        if (file.StartsWith("CHANGELOG", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static IEnumerable<(string Original, string Normalized)> Files(IEnumerable<string> entries) =>
        entries.Select(e => (e, NormalizeEntry(e))).Where(t => !IsDirectoryEntry(t.Item2));

    /// <summary>Maps a Thunderstore package zip into the profile, owning <c>BepInEx/plugins/&lt;folderName&gt;</c>.</summary>
    public static IReadOnlyList<InstallTarget> MapThunderstore(IEnumerable<string> entries, string folderName, bool keepMeta)
    {
        var result = new List<InstallTarget>();
        foreach (var (original, normalized) in Files(entries))
        {
            var path = normalized;
            var segs = path.Split('/');
            if (segs.Length > 1 && segs[0].Equals("BepInEx", StringComparison.OrdinalIgnoreCase))
            {
                path = string.Join('/', segs.Skip(1));
                segs = path.Split('/');
            }

            var top = segs[0].ToLowerInvariant();
            var rest = string.Join('/', segs.Skip(1));
            string? target;
            if (segs.Length > 1 && SubdirRoots.Contains(top))
                target = $"BepInEx/{top}/{folderName}/{rest}";
            else if (segs.Length > 1 && top == "config")
                target = $"BepInEx/config/{rest}";
            else if (segs.Length == 1 && MetaFiles.Contains(top))
                target = keepMeta ? $"BepInEx/plugins/{folderName}/{segs[0]}" : null;
            else
                target = $"BepInEx/plugins/{folderName}/{path}";

            if (target != null && !(!keepMeta && IsSkippedForLocal(path)))
                result.Add(new InstallTarget(original, target));
        }
        return result;
    }

    /// <summary>
    /// BepInExPack zips wrap the profile root in a folder (<c>BepInExPack_Valheim/</c>); its contents go to the profile root.
    /// </summary>
    public static IReadOnlyList<InstallTarget> MapBepInExPack(IEnumerable<string> entries)
    {
        var files = Files(entries).ToList();
        var preloader = files.Select(f => f.Normalized)
            .FirstOrDefault(n => n.EndsWith("BepInEx/core/BepInEx.Preloader.dll", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Zip BepInExPack tidak berisi BepInEx/core/BepInEx.Preloader.dll");
        var prefix = preloader[..^"BepInEx/core/BepInEx.Preloader.dll".Length];
        return files
            .Where(f => f.Normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && f.Normalized.Length > prefix.Length)
            .Select(f => new InstallTarget(f.Original, f.Normalized[prefix.Length..]))
            .ToList();
    }

    /// <summary>Decides the layout of a user-supplied zip (drag &amp; drop / "Pasang file…").</summary>
    public static LocalLayout DetectLocal(IEnumerable<string> entries, string zipStem, string? manifestName)
    {
        var all = Files(entries).ToList();
        if (all.Count == 0) throw new InvalidDataException("Zip kosong.");

        // Unwrap a single wrapper folder around a Thunderstore-style package ("Foo-1.0.0/manifest.json").
        var prefix = "";
        var tops = all.Select(f => f.Normalized.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (tops.Count == 1 && all.All(f => f.Normalized.Contains('/')))
        {
            var inner = all.Select(f => f.Normalized[(tops[0].Length + 1)..]).ToList();
            if (inner.Any(n => n.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)) ||
                inner.Any(n => n.Contains('/') && ThunderstoreRoots.Contains(n.Split('/')[0].ToLowerInvariant())))
                prefix = tops[0] + "/";
        }

        var files = all
            .Select(f => (f.Original, Normalized: f.Normalized[prefix.Length..]))
            .ToList();

        var hasManifest = files.Any(f => f.Normalized.Equals("manifest.json", StringComparison.OrdinalIgnoreCase));
        var hasTsRoot = files.Any(f => f.Normalized.Contains('/') &&
                                       ThunderstoreRoots.Contains(f.Normalized.Split('/')[0].ToLowerInvariant()));
        var kept = files.Where(f => !IsSkippedForLocal(f.Normalized)).ToList();
        if (kept.Count == 0) throw new InvalidDataException("Zip tidak berisi file plugin.");

        if (hasManifest || hasTsRoot)
        {
            var name = SanitizeFolderName(string.IsNullOrWhiteSpace(manifestName) ? zipStem : manifestName!);
            var targets = MapThunderstore(kept.Select(k => k.Normalized), name, keepMeta: false)
                .Select(t => t with { Entry = kept.First(k => k.Normalized == t.Entry).Original })
                .ToList();
            // "plugins/<Name>/<Name>.dll" would end up in plugins/<Name>/<Name>/; drop the redundant level
            // so the folder matches what r2modman-era manual installs look like.
            var nested = $"BepInEx/plugins/{name}/{name}/";
            var pluginTargets = targets.Where(t => t.Target.StartsWith($"BepInEx/plugins/{name}/", StringComparison.Ordinal)).ToList();
            if (pluginTargets.Count > 0 && pluginTargets.All(t => t.Target.StartsWith(nested, StringComparison.OrdinalIgnoreCase)))
                targets = targets.Select(t => t.Target.StartsWith(nested, StringComparison.OrdinalIgnoreCase)
                    ? t with { Target = $"BepInEx/plugins/{name}/{t.Target[nested.Length..]}" }
                    : t).ToList();
            return new LocalLayout(LocalLayoutKind.Thunderstore, new[] { new InstallGroup(name, targets) });
        }

        if (!kept.Any(f => f.Normalized.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Tidak ada file .dll di dalam zip.");

        var groups = new List<InstallGroup>();
        var folderGroups = kept.Where(f => f.Normalized.Contains('/'))
            .GroupBy(f => f.Normalized.Split('/')[0], StringComparer.OrdinalIgnoreCase)
            .ToList();
        var looseFiles = kept.Where(f => !f.Normalized.Contains('/')).ToList();
        var stemFiles = new List<InstallTarget>();
        var stem = SanitizeFolderName(zipStem);

        foreach (var g in folderGroups)
        {
            var folder = SanitizeFolderName(g.Key);
            var hasDll = g.Any(f => f.Normalized.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
            if (hasDll)
            {
                groups.Add(new InstallGroup(folder,
                    g.Select(f => new InstallTarget(f.Original, $"BepInEx/plugins/{folder}/{f.Normalized[(g.Key.Length + 1)..]}")).ToList()));
            }
            else
            {
                // Asset folder next to loose dlls belongs to the zip-stem plugin.
                stemFiles.AddRange(g.Select(f => new InstallTarget(f.Original, $"BepInEx/plugins/{stem}/{f.Normalized}")));
            }
        }

        var looseDlls = looseFiles.Where(f => f.Normalized.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToList();
        if (looseDlls.Count > 0)
        {
            stemFiles.AddRange(looseFiles.Select(f => new InstallTarget(f.Original, $"BepInEx/plugins/{stem}/{f.Normalized}")));
            groups.Add(new InstallGroup(stem, stemFiles));
            return new LocalLayout(groups.Count == 1 ? LocalLayoutKind.LooseDlls : LocalLayoutKind.Folders, groups);
        }

        // Without loose dlls, loose readme/txt files and dll-less folders are not part of any plugin.
        return new LocalLayout(LocalLayoutKind.Folders, groups);
    }

    /// <summary>Layout for a bare .dll: <c>BepInEx/plugins/&lt;stem&gt;/&lt;file&gt;.dll</c>.</summary>
    public static LocalLayout ForDll(string dllFileName)
    {
        var stem = SanitizeFolderName(Path.GetFileNameWithoutExtension(dllFileName));
        return new LocalLayout(LocalLayoutKind.SingleDll,
            new[] { new InstallGroup(stem, new[] { new InstallTarget(dllFileName, $"BepInEx/plugins/{stem}/{Path.GetFileName(dllFileName)}") }) });
    }

    public static string SanitizeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }).ToHashSet();
        var cleaned = new string(name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim('.', ' ');
        return string.IsNullOrEmpty(cleaned) ? "plugin" : cleaned;
    }

    /// <summary>The mod folders a set of targets owns (e.g. <c>BepInEx/plugins/X</c>, <c>BepInEx/patchers/X</c>).</summary>
    public static IReadOnlyList<string> OwnedFolders(IEnumerable<InstallTarget> targets)
    {
        var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in targets)
        {
            var segs = t.Target.Split('/');
            if (segs.Length >= 4 && segs[0] == "BepInEx" && SubdirRoots.Contains(segs[1]))
                set.Add($"BepInEx/{segs[1]}/{segs[2]}");
        }
        return set.ToList();
    }
}
