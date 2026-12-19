using System.Reflection;

namespace SurabilityLauncher.Core;

/// <summary>Constants shared by the app, the CLI and the admin publisher.</summary>
public static class AppInfo
{
    public const string AppName = "Surability Launcher";
    public const string RepoOwner = "mfsuada";
    public const string RepoName = "surability-launcher";
    public const string RepoBranch = "main";
    public const string DefaultProfileName = "Surability";
    public const int ValheimAppId = 892970;
    public const string ManifestRepoPath = "manifest/surability.json";
    public const string ManifestConfigRepoDir = "manifest/config";
    public const string PluginZipAuthor = "Fajar";
    public const string CredentialTarget = "SurabilityLauncher/github";

    public static readonly string DefaultManifestUrl =
        $"https://raw.githubusercontent.com/{RepoOwner}/{RepoName}/{RepoBranch}/{ManifestRepoPath}";

    public static readonly string LatestReleaseApiUrl =
        $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    public static readonly string RepoUrl = $"https://github.com/{RepoOwner}/{RepoName}";

    /// <summary>Thunderstore returns 403 to bare HTTP clients, so every request carries a browser-like agent.</summary>
    public const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36 SurabilityLauncher";

    /// <summary>Plugins that belong to the admin only and must never be published.</summary>
    public static readonly IReadOnlyList<string> AlwaysPrivate = new[] { "PovCannonWeapon", "PovCannonQuiver" };

    public static bool IsAlwaysPrivate(string idOrName) =>
        AlwaysPrivate.Any(p => idOrName.Contains(p, StringComparison.OrdinalIgnoreCase));

    public static string Version
    {
        get
        {
            var asm = typeof(AppInfo).Assembly;
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (string.IsNullOrEmpty(info)) return asm.GetName().Version?.ToString(3) ?? "0.0.0";
            var plus = info.IndexOf('+');
            return plus >= 0 ? info[..plus] : info;
        }
    }
}
