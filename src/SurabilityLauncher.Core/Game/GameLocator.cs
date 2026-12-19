using System.Text.RegularExpressions;
using SurabilityLauncher.Core.Platform;

namespace SurabilityLauncher.Core.Game;

/// <summary>Finds Steam and the Valheim install folder (registry + libraryfolders.vdf + appmanifest).</summary>
public static partial class GameLocator
{
    [GeneratedRegex("\"path\"\\s+\"(?<p>[^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPathRegex();

    [GeneratedRegex("\"installdir\"\\s+\"(?<d>[^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex InstallDirRegex();

    /// <summary>Library roots listed in <c>libraryfolders.vdf</c> (VDF escapes backslashes as <c>\\</c>).</summary>
    public static IReadOnlyList<string> ParseLibraryFolders(string vdf) =>
        VdfPathRegex().Matches(vdf).Select(m => m.Groups["p"].Value.Replace(@"\\", @"\")).ToList();

    public static string? ParseInstallDir(string acf)
    {
        var m = InstallDirRegex().Match(acf);
        return m.Success ? m.Groups["d"].Value : null;
    }

    public static string? FindGameDir(string? steamPath, int appId = AppInfo.ValheimAppId)
    {
        if (string.IsNullOrEmpty(steamPath)) return null;
        var libs = new List<string> { steamPath };
        var vdf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf)) libs.AddRange(ParseLibraryFolders(File.ReadAllText(vdf)));
        foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var acf = Path.Combine(lib, "steamapps", $"appmanifest_{appId}.acf");
            if (!File.Exists(acf)) continue;
            var dir = ParseInstallDir(File.ReadAllText(acf)) ?? "Valheim";
            var full = Path.Combine(lib, "steamapps", "common", dir);
            if (Directory.Exists(full)) return full;
        }
        var guess = Path.Combine(steamPath, "steamapps", "common", "Valheim");
        return Directory.Exists(guess) ? guess : null;
    }

    public static (string? SteamExe, string? GameDir) Detect(IPlatform platform, LauncherSettings settings)
    {
        var steamExe = !string.IsNullOrWhiteSpace(settings.SteamExe) && File.Exists(settings.SteamExe)
            ? settings.SteamExe
            : platform.FindSteamExe();
        var gameDir = !string.IsNullOrWhiteSpace(settings.GameDir) && Directory.Exists(settings.GameDir)
            ? settings.GameDir
            : FindGameDir(platform.FindSteamPath());
        return (steamExe, gameDir);
    }
}
