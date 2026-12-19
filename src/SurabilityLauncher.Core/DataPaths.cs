namespace SurabilityLauncher.Core;

/// <summary>
/// Layout of the launcher's data folder (default <c>%USERPROFILE%\Documents\Surability-Valheim</c>).
/// </summary>
public sealed class DataPaths
{
    public DataPaths(string root)
    {
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }
    public string SettingsFile => Path.Combine(Root, "launcher.json");
    public string ProfilesDir => Path.Combine(Root, "profiles");
    public string CacheDir => Path.Combine(Root, "cache");
    public string ThunderstoreCacheDir => Path.Combine(CacheDir, "thunderstore");
    public string PluginCacheDir => Path.Combine(CacheDir, "plugins");
    public string ManifestCacheFile => Path.Combine(CacheDir, "manifest.json");
    public string ThunderstoreIndexFile => Path.Combine(CacheDir, "thunderstore-index.json");
    public string LogsDir => Path.Combine(Root, "logs");
    public string LogFile => Path.Combine(LogsDir, "launcher.log");

    public string ProfileDir(string profileName) => Path.Combine(ProfilesDir, profileName);

    /// <summary>The data dir lives under the real user folder, not the (possibly OneDrive-redirected) Documents shell folder.</summary>
    public static DataPaths Default()
    {
        var overrideRoot = Environment.GetEnvironmentVariable("SURABILITY_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(overrideRoot)) return new DataPaths(overrideRoot);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new DataPaths(Path.Combine(home, "Documents", "Surability-Valheim"));
    }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(ProfilesDir);
        Directory.CreateDirectory(ThunderstoreCacheDir);
        Directory.CreateDirectory(PluginCacheDir);
        Directory.CreateDirectory(LogsDir);
    }
}
