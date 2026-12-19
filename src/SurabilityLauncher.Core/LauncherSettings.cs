using System.Text.Json;
using SurabilityLauncher.Core.Util;

namespace SurabilityLauncher.Core;

/// <summary>Contents of <c>launcher.json</c>. Never holds credentials.</summary>
public sealed class LauncherSettings
{
    public string? GameDir { get; set; }
    public string? SteamExe { get; set; }
    public string ActiveProfile { get; set; } = AppInfo.DefaultProfileName;
    public string ManifestUrl { get; set; } = AppInfo.DefaultManifestUrl;
    public bool AdminMode { get; set; }
    public string? AdminProfile { get; set; }

    /// <summary>
    /// <c>direct</c> (default): start valheim.exe with Doorstop loaded from the profile.
    /// <c>steam</c>: classic r2modman way, <c>steam.exe -applaunch</c> + the game folder's winhttp.dll proxy.
    /// </summary>
    public string LaunchMode { get; set; } = "direct";

    public static LauncherSettings Load(DataPaths paths)
    {
        try
        {
            if (File.Exists(paths.SettingsFile))
            {
                var s = JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(paths.SettingsFile), JsonUtil.Options);
                if (s != null)
                {
                    if (string.IsNullOrWhiteSpace(s.ManifestUrl)) s.ManifestUrl = AppInfo.DefaultManifestUrl;
                    if (string.IsNullOrWhiteSpace(s.ActiveProfile)) s.ActiveProfile = AppInfo.DefaultProfileName;
                    return s;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"launcher.json unreadable, using defaults: {ex.Message}");
        }
        return new LauncherSettings();
    }

    public void Save(DataPaths paths)
    {
        Directory.CreateDirectory(paths.Root);
        FileUtil.WriteAllTextAtomic(paths.SettingsFile, JsonSerializer.Serialize(this, JsonUtil.Options));
    }
}
