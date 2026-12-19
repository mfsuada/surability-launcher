using SurabilityLauncher.Core.Install;
using SurabilityLauncher.Core.Platform;
using SurabilityLauncher.Core.Profiles;

namespace SurabilityLauncher.Core.Game;

/// <summary>
/// Starts Valheim with the profile's BepInEx. Default: valheim.exe started directly (Steam must be running) with
/// Doorstop loaded from the profile, so nothing depends on the game folder's winhttp.dll or on Steam forwarding
/// arguments. Fallback / <c>launchMode: steam</c>: r2modman style <c>steam.exe -applaunch</c> + doorstop arguments.
/// </summary>
public static class GameLauncher
{
    public static IReadOnlyList<string> DoorstopArgs(Profile profile) => new[]
    {
        "--doorstop-enabled", "true",
        "--doorstop-target-assembly", profile.PreloaderDll,
    };

    public static IReadOnlyList<string> ModdedArgs(Profile profile, int appId = AppInfo.ValheimAppId) =>
        new[] { "-applaunch", appId.ToString() }.Concat(DoorstopArgs(profile)).ToList();

    /// <summary>Doorstop stays installed in the game folder, so vanilla explicitly turns it off (r2modman does the same).</summary>
    public static IReadOnlyList<string> VanillaArgs(int appId = AppInfo.ValheimAppId) =>
        new[] { "-applaunch", appId.ToString(), "--doorstop-enabled", "false" };

    public static IReadOnlyDictionary<string, string> SteamEnv(int appId = AppInfo.ValheimAppId) =>
        new Dictionary<string, string> { ["SteamAppId"] = appId.ToString(), ["SteamGameId"] = appId.ToString() };

    public static string DoorstopDll(Profile profile) => Path.Combine(profile.Root, "winhttp.dll");

    public sealed record LaunchCheck(bool Ok, string? Problem);

    public static LaunchCheck CheckModded(IPlatform platform, Profile profile, string? steamExe, string? gameDir)
    {
        if (platform.IsProcessRunning("valheim")) return new(false, "Valheim sudah berjalan.");
        if (string.IsNullOrEmpty(steamExe) || !File.Exists(steamExe)) return new(false, "steam.exe tidak ditemukan. Atur di Pengaturan.");
        if (!profile.HasBepInEx) return new(false, $"BepInEx belum terpasang di profil {profile.Name}. Jalankan Sync dulu.");
        if (string.IsNullOrEmpty(gameDir) || !File.Exists(Path.Combine(gameDir, "valheim.exe")))
            return new(false, "Folder game Valheim tidak ditemukan. Atur di Pengaturan.");
        return new(true, null);
    }

    public static bool UseDirect(IPlatform platform, LauncherSettings settings, Profile profile) =>
        platform.SupportsDirectLaunch &&
        !string.Equals(settings.LaunchMode, "steam", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(DoorstopDll(profile));

    /// <summary>Starts Steam (minimised) if needed and waits until a user is logged in.</summary>
    public static async Task<bool> EnsureSteamReadyAsync(IPlatform platform, string steamExe, IProgress<string>? progress, TimeSpan timeout, CancellationToken ct)
    {
        if (platform.IsSteamReady()) return true;
        if (!platform.IsProcessRunning("steam"))
        {
            progress?.Report("Menjalankan Steam…");
            AppLog.Info("Steam not running, starting it");
            platform.StartProcess(steamExe, new[] { "-silent" });
        }
        progress?.Report("Menunggu Steam siap (login)…");
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(1000, ct).ConfigureAwait(false);
            if (platform.IsSteamReady())
            {
                await Task.Delay(3000, ct).ConfigureAwait(false); // let Steam finish signing in
                return true;
            }
        }
        return false;
    }

    /// <summary>Launches modded. Returns null on success or a problem description (Indonesian).</summary>
    public static async Task<string?> LaunchModdedAsync(IPlatform platform, LauncherSettings settings, Profile profile, string steamExe, string gameDir,
        IProgress<string>? progress, CancellationToken ct)
    {
        if (UseDirect(platform, settings, profile))
        {
            if (!await EnsureSteamReadyAsync(platform, steamExe, progress, TimeSpan.FromSeconds(120), ct).ConfigureAwait(false))
                return "Steam belum siap. Buka Steam dan login dulu, lalu klik Main lagi.";
            var exe = Path.Combine(gameDir, "valheim.exe");
            var args = DoorstopArgs(profile);
            AppLog.Info($"Launch modded (direct): {exe} {string.Join(' ', args)}");
            progress?.Report("Menjalankan Valheim…");
            var result = platform.StartGameWithDoorstop(exe, args, gameDir, SteamEnv(), DoorstopDll(profile));
            AppLog.Info($"Direct launch pid {result.ProcessId}: doorstop {(result.DoorstopLoaded ? "loaded" : "NOT loaded")} — {result.Detail}");
            return result.DoorstopLoaded ? null : $"Valheim jalan tanpa mod: {result.Detail}";
        }

        PackageInstaller.EnsureDoorstopInGame(profile, gameDir);
        var steamArgs = ModdedArgs(profile);
        AppLog.Info($"Launch modded (steam): {steamExe} {string.Join(' ', steamArgs)}");
        platform.StartProcess(steamExe, steamArgs);
        return null;
    }

    public static void LaunchVanilla(IPlatform platform, string steamExe)
    {
        var args = VanillaArgs();
        AppLog.Info($"Launch vanilla: {steamExe} {string.Join(' ', args)}");
        platform.StartProcess(steamExe, args);
    }
}
