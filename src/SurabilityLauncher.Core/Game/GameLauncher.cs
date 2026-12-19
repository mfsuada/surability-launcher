using SurabilityLauncher.Core.Install;
using SurabilityLauncher.Core.Platform;
using SurabilityLauncher.Core.Profiles;

namespace SurabilityLauncher.Core.Game;

/// <summary>Starts Valheim through Steam, pointing Unity Doorstop at the profile's BepInEx (r2modman style).</summary>
public static class GameLauncher
{
    public static IReadOnlyList<string> ModdedArgs(Profile profile, int appId = AppInfo.ValheimAppId) => new[]
    {
        "-applaunch", appId.ToString(),
        "--doorstop-enabled", "true",
        "--doorstop-target-assembly", profile.PreloaderDll,
    };

    /// <summary>Doorstop stays installed in the game folder, so vanilla explicitly turns it off (r2modman does the same).</summary>
    public static IReadOnlyList<string> VanillaArgs(int appId = AppInfo.ValheimAppId) =>
        new[] { "-applaunch", appId.ToString(), "--doorstop-enabled", "false" };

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

    public static void LaunchModded(IPlatform platform, Profile profile, string steamExe, string gameDir)
    {
        PackageInstaller.EnsureDoorstopInGame(profile, gameDir);
        var args = ModdedArgs(profile);
        AppLog.Info($"Launch modded: {steamExe} {string.Join(' ', args)}");
        platform.StartProcess(steamExe, args);
    }

    public static void LaunchVanilla(IPlatform platform, string steamExe)
    {
        var args = VanillaArgs();
        AppLog.Info($"Launch vanilla: {steamExe} {string.Join(' ', args)}");
        platform.StartProcess(steamExe, args);
    }
}
