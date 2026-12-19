namespace SurabilityLauncher.Core.Profiles;

/// <summary>A launcher profile: a BepInEx root (like an r2modman profile) plus <c>mods.json</c>.</summary>
public sealed class Profile
{
    public Profile(string name, string root)
    {
        Name = name;
        Root = Path.GetFullPath(root);
    }

    public string Name { get; }
    public string Root { get; }
    public string StateFile => Path.Combine(Root, "mods.json");
    public string BepInExDir => Path.Combine(Root, "BepInEx");
    public string PluginsDir => Path.Combine(BepInExDir, "plugins");
    public string ConfigDir => Path.Combine(BepInExDir, "config");
    public string PatchersDir => Path.Combine(BepInExDir, "patchers");
    public string CoreDir => Path.Combine(BepInExDir, "core");
    public string PreloaderDll => Path.Combine(CoreDir, "BepInEx.Preloader.dll");
    public string LogOutputFile => Path.Combine(BepInExDir, "LogOutput.log");

    public bool HasBepInEx => File.Exists(PreloaderDll);

    public ModsState LoadState() => ModsState.Load(StateFile);
    public void SaveState(ModsState state) => state.Save(StateFile);

    public string Full(string relative) => Util.FileUtil.SafeCombine(Root, relative);

    public void EnsureCreated()
    {
        Directory.CreateDirectory(PluginsDir);
        Directory.CreateDirectory(ConfigDir);
        Directory.CreateDirectory(PatchersDir);
        Directory.CreateDirectory(CoreDir);
    }
}

public sealed class ProfileManager
{
    private readonly DataPaths _paths;

    public ProfileManager(DataPaths paths) => _paths = paths;

    public IReadOnlyList<string> List() =>
        Directory.Exists(_paths.ProfilesDir)
            ? Directory.GetDirectories(_paths.ProfilesDir).Select(Path.GetFileName).OfType<string>()
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList()
            : Array.Empty<string>();

    public static bool IsValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 64 && name.Trim() == name &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.IndexOfAny(new[] { '/', '\\', ':' }) < 0 &&
        name != "." && name != "..";

    public Profile Get(string name)
    {
        if (!IsValidName(name)) throw new ArgumentException($"Nama profil tidak valid: '{name}'");
        return new Profile(name, _paths.ProfileDir(name));
    }

    public bool Exists(string name) => IsValidName(name) && Directory.Exists(_paths.ProfileDir(name));

    public Profile Create(string name)
    {
        var p = Get(name);
        p.EnsureCreated();
        if (!File.Exists(p.StateFile)) p.SaveState(new ModsState());
        return p;
    }

    public void Delete(string name)
    {
        var p = Get(name);
        Util.FileUtil.DeleteDirectoryIfExists(p.Root);
    }
}
