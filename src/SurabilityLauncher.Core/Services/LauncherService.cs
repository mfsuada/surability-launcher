using System.Text;
using SurabilityLauncher.Core.Game;
using SurabilityLauncher.Core.Install;
using SurabilityLauncher.Core.Logs;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Platform;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Thunderstore;

namespace SurabilityLauncher.Core.Services;

public sealed record LogCheckResult(LogReport Report, IReadOnlyList<string> EnabledButNotLoaded, DateTime LogTime);

/// <summary>Operations shared by the GUI and the CLI flags.</summary>
public sealed class LauncherService
{
    public LauncherService(DataPaths paths, LauncherSettings settings, IPlatform platform)
    {
        Paths = paths;
        Settings = settings;
        Platform = platform;
        Profiles = new ProfileManager(paths);
        Thunderstore = new ThunderstoreClient(paths);
        Manifests = new ManifestClient(paths);
        Fetcher = new HttpFileFetcher();
    }

    public DataPaths Paths { get; }
    public LauncherSettings Settings { get; }
    public IPlatform Platform { get; }
    public ProfileManager Profiles { get; }
    public ThunderstoreClient Thunderstore { get; }
    public ManifestClient Manifests { get; }
    public IFileFetcher Fetcher { get; }

    public static LauncherService CreateDefault()
    {
        var paths = DataPaths.Default();
        paths.EnsureCreated();
        AppLog.Init(paths);
        var settings = LauncherSettings.Load(paths);
        return new LauncherService(paths, settings, PlatformFactory.Create());
    }

    public void SaveSettings() => Settings.Save(Paths);

    public Profile GetOrCreateProfile(string name) => Profiles.Exists(name) ? Profiles.Get(name) : Profiles.Create(name);

    public Task<ManifestFetchResult> FetchManifestAsync(CancellationToken ct) => Manifests.FetchAsync(Settings.ManifestUrl, ct);

    public SyncPlan Plan(Profile profile, SyncManifest manifest) => SyncPlanner.Plan(manifest, profile.LoadState(), profile);

    public Task<SyncResult> SyncAsync(Profile profile, SyncManifest manifest, SyncPlan plan, IProgress<SyncProgress>? progress, CancellationToken ct) =>
        new SyncExecutor(Thunderstore, Fetcher, Paths).ExecuteAsync(profile, manifest, plan, progress, ct);

    public IReadOnlyList<ModEntry> InstallLocal(Profile profile, string file)
    {
        profile.EnsureCreated();
        var state = profile.LoadState();
        var entries = PackageInstaller.InstallLocalFile(profile, file);
        foreach (var e in entries)
        {
            var old = state.Find(e.Id);
            if (old?.Publish != null) e.Publish = old.Publish;
            state.Upsert(e);
        }
        profile.SaveState(state);
        AppLog.Info($"Installed local file {Path.GetFileName(file)} → {string.Join(", ", entries.Select(e => e.Id))}");
        return entries;
    }

    /// <param name="source">Null: keeps <see cref="ModSource.Manifest"/> when updating a manifest mod (admin), else Thunderstore.</param>
    /// <param name="dependencyVersion">Version for a missing dependency; default = its latest on Thunderstore (tests pass a fixed one).</param>
    public async Task<ModEntry> InstallFromThunderstoreAsync(Profile profile, PackageRef pkg, IProgress<(long, long?)>? progress, CancellationToken ct,
        ModSource? source = null, Func<PackageRef, string?>? dependencyVersion = null)
    {
        profile.EnsureCreated();
        var state = profile.LoadState();
        var zip = await Thunderstore.GetPackageZipAsync(pkg, progress, ct).ConfigureAwait(false);
        var old = state.Find(pkg.Id);
        var src = source ?? (old?.Source == ModSource.Manifest ? ModSource.Manifest : ModSource.Thunderstore);
        if (old != null) PackageInstaller.Uninstall(profile, old);
        var entry = PackageInstaller.InstallThunderstoreZip(profile, zip, pkg, src);
        if (old != null)
        {
            // An update keeps the user's choices.
            entry.Publish = old.Publish;
            if (!old.Enabled) ModToggler.SetEnabled(profile, entry, false);
        }
        state.Upsert(entry);
        // Dependencies not yet in the profile, at their latest version.
        foreach (var depText in entry.Dependencies)
        {
            if (!PackageRef.TryParse(depText, out var dep) || dep.Name.StartsWith("BepInExPack", StringComparison.OrdinalIgnoreCase)) continue;
            if (state.Find(dep.Id) != null) continue;
            var ver = dependencyVersion != null
                ? dependencyVersion(dep)
                : await Thunderstore.GetLatestVersionAsync(dep.Author, dep.Name, ct).ConfigureAwait(false) ?? dep.Version;
            if (ver == null) continue;
            profile.SaveState(state);
            await InstallFromThunderstoreAsync(profile, dep with { Version = ver }, null, ct, src, dependencyVersion).ConfigureAwait(false);
            state = profile.LoadState();
        }
        profile.SaveState(state);
        return entry;
    }

    public ModEntry SetEnabled(Profile profile, string id, bool enabled)
    {
        var state = profile.LoadState();
        var entry = state.Find(id) ?? throw new KeyNotFoundException($"Mod '{id}' tidak ada di profil {profile.Name}.");
        ModToggler.SetEnabled(profile, entry, enabled);
        profile.SaveState(state);
        AppLog.Info($"{(enabled ? "Enabled" : "Disabled")} {id} in {profile.Name}");
        return entry;
    }

    public void SetPublish(Profile profile, string id, bool publish)
    {
        if (AppInfo.IsAlwaysPrivate(id)) throw new InvalidOperationException($"{id} selalu pribadi.");
        var state = profile.LoadState();
        var entry = state.Find(id) ?? throw new KeyNotFoundException(id);
        entry.Publish = publish;
        profile.SaveState(state);
    }

    public void SetConfigPublish(Profile profile, string file, bool publish, string mode)
    {
        if (publish && AppInfo.IsAlwaysPrivate(file)) throw new InvalidOperationException($"{file} milik plugin pribadi.");
        var state = profile.LoadState();
        var cs = state.Config(file);
        cs.Publish = publish;
        cs.Mode = mode;
        profile.SaveState(state);
    }

    public void Remove(Profile profile, string id)
    {
        var state = profile.LoadState();
        var entry = state.Find(id) ?? throw new KeyNotFoundException(id);
        PackageInstaller.Uninstall(profile, entry);
        state.Remove(id);
        profile.SaveState(state);
        AppLog.Info($"Removed {id} from {profile.Name}");
    }

    public LogCheckResult? CheckLog(Profile profile)
    {
        if (!File.Exists(profile.LogOutputFile)) return null;
        var report = LogParser.ParseFile(profile.LogOutputFile);
        var state = profile.LoadState();
        var enabled = state.Mods
            .Where(m => m.Enabled && m.Kind != ModKind.BepInEx)
            .Select(m => (m, PluginInspector.GuidsForMod(profile, m)))
            .ToList();
        return new LogCheckResult(report, LogParser.EnabledButNotLoaded(report, enabled), File.GetLastWriteTime(profile.LogOutputFile));
    }

    public (string? SteamExe, string? GameDir) DetectGame() => GameLocator.Detect(Platform, Settings);

    /// <summary>Starts the game modded through Steam. Returns null on success or the problem in Indonesian.</summary>
    public async Task<string?> PlayModdedAsync(Profile profile, IProgress<string>? progress, CancellationToken ct)
    {
        var (steam, game) = DetectGame();
        var check = GameLauncher.CheckModded(Platform, profile, steam, game);
        if (!check.Ok) return check.Problem;
        return await GameLauncher.LaunchModdedAsync(Platform, Settings, profile, steam!, game!, progress, ct).ConfigureAwait(false);
    }

    public string? PlayVanilla()
    {
        var (steam, _) = DetectGame();
        if (Platform.IsProcessRunning("valheim")) return "Valheim sudah berjalan.";
        if (string.IsNullOrEmpty(steam) || !File.Exists(steam)) return "steam.exe tidak ditemukan. Atur di Pengaturan.";
        GameLauncher.LaunchVanilla(Platform, steam);
        return null;
    }

    /// <summary>
    /// Creates "Main &lt;profile&gt;.lnk" on the desktop → <c>SurabilityLauncher.exe --profile "&lt;profile&gt;"</c>: it opens the
    /// launcher window with that profile and checks for updates; the game starts only from the Main button.
    /// </summary>
    public string CreateDesktopShortcut(string profileName, string exePath, string? folder = null)
    {
        var lnk = Path.Combine(folder ?? Platform.DesktopDir, ShortcutFileName(profileName));
        Platform.CreateShortcut(lnk, exePath, ShortcutArguments(profileName), Path.GetDirectoryName(exePath) ?? "", exePath,
            ShortcutDescription(profileName));
        AppLog.Info($"Created shortcut {lnk}");
        return lnk;
    }

    public static string ShortcutFileName(string profileName) => $"Main {profileName}.lnk";

    public static string ShortcutArguments(string profileName) => $"--profile \"{profileName}\"";

    public static string ShortcutDescription(string profileName) => $"Buka Surability Launcher (profil {profileName}) dan cek update";

    public string Diagnostics(Profile profile, SyncManifest? manifest)
    {
        var (steam, game) = DetectGame();
        var state = profile.LoadState();
        var sb = new StringBuilder();
        sb.AppendLine($"{AppInfo.AppName} {AppInfo.Version}");
        sb.AppendLine($"OS: {Environment.OSVersion}");
        sb.AppendLine($"Data: {Paths.Root}");
        sb.AppendLine($"Profil: {profile.Name} ({profile.Root})");
        sb.AppendLine($"Steam: {steam ?? "-"}");
        sb.AppendLine($"Game: {game ?? "-"}");
        sb.AppendLine($"winhttp.dll di folder game: {(game != null && File.Exists(Path.Combine(game, "winhttp.dll")) ? "ada" : "TIDAK ADA")}");
        sb.AppendLine($"BepInEx di profil: {(profile.HasBepInEx ? "ada" : "TIDAK ADA")}");
        sb.AppendLine($"Manifest: r{manifest?.Revision.ToString() ?? "?"}, profil tersinkron r{state.SyncedRevision}");
        sb.AppendLine($"Mod ({state.Mods.Count}):");
        foreach (var m in state.Mods.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase))
            sb.AppendLine($"  {(m.Enabled ? "[x]" : "[ ]")} {m.Id} {m.Version} ({m.Source})");
        var log = CheckLog(profile);
        if (log != null)
        {
            sb.AppendLine($"LogOutput.log {log.LogTime:yyyy-MM-dd HH:mm}: {log.Report.Loaded.Count} plugin dimuat, {log.Report.TotalErrors} error, {log.Report.Issues.Count} masalah");
            foreach (var i in log.Report.Issues.Take(10)) sb.AppendLine($"  {i.Kind}: {i.Message}");
            foreach (var n in log.EnabledButNotLoaded) sb.AppendLine($"  aktif tapi tidak dimuat: {n}");
        }
        return sb.ToString();
    }
}
