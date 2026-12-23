using SurabilityLauncher.Core;
using SurabilityLauncher.Core.Admin;
using SurabilityLauncher.Core.Cli;
using SurabilityLauncher.Core.Import;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Services;
using SurabilityLauncher.Core.Updates;
using SurabilityLauncher.Services;

namespace SurabilityLauncher.Cli;

public static class CliRunner
{
    public static async Task<int> RunAsync(CliArgs args)
    {
        UseUtf8Output();
        if (args.Command == "--version") { Console.WriteLine(AppInfo.Version); return 0; }
        if (args.Command == "--help") { Console.WriteLine(CliArgs.Help); return 0; }

        var svc = LauncherService.CreateDefault();
        AppLog.EchoToConsole = true;
        AppLog.Info($"{AppInfo.AppName} {AppInfo.Version} CLI {args.Command} {string.Join(' ', args.Values)}");
        try
        {
            return args.Command switch
            {
                "--sync" => await Sync(svc, Arg(args, 0, svc.Settings.ActiveProfile), apply: args.Yes),
                "--plan" => await Sync(svc, Arg(args, 0, svc.Settings.ActiveProfile), apply: false),
                "--install" => Install(svc, args),
                "--toggle" => Toggle(svc, args),
                "--check-log" => CheckLog(svc, Arg(args, 0, svc.Settings.ActiveProfile)),
                "--list" => List(svc, Arg(args, 0, svc.Settings.ActiveProfile)),
                "--import-r2" => await ImportR2(svc, args),
                "--create-shortcut" => Shortcut(svc, Arg(args, 0, AppInfo.DefaultProfileName), args.Dir),
                "--check-updates" => await CheckUpdates(svc, Arg(args, 0, svc.Settings.ActiveProfile)),
                "--publish-preview" => await PublishPreview(svc, Arg(args, 0, svc.Settings.ActiveProfile)),
                _ => Usage(),
            };
        }
        catch (Exception ex)
        {
            AppLog.Error($"{args.Command} failed", ex);
            Console.Error.WriteLine($"GAGAL: {ex.Message}");
            return 1;
        }
    }

    private static void UseUtf8Output()
    {
        try
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        }
        catch (IOException)
        {
            // No console (stdout is a pipe): write UTF-8 to the redirected handle directly.
            var utf8 = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true };
            Console.SetOut(utf8);
            Console.SetError(utf8);
        }
    }

    private static string Arg(CliArgs a, int i, string fallback) => i < a.Values.Count ? a.Values[i] : fallback;

    private static int Usage()
    {
        Console.WriteLine(CliArgs.Help);
        return 2;
    }

    private static async Task<int> Sync(LauncherService svc, string profileName, bool apply)
    {
        var fetched = await svc.FetchManifestAsync(CancellationToken.None);
        if (fetched.Manifest == null)
        {
            Console.WriteLine($"Manifest tidak bisa diambil: {fetched.Error}");
            return 1;
        }
        var m = fetched.Manifest;
        Console.WriteLine($"Manifest {m.Name} r{m.Revision} ({m.UpdatedAt}){(fetched.FromCache ? " [cache, offline]" : "")}: {m.Notes}");
        var profile = svc.GetOrCreateProfile(profileName);
        var plan = svc.Plan(profile, m);
        Console.WriteLine($"Profil {profile.Name}: tersinkron r{plan.SyncedRevision}, {plan.Actions.Count} aksi, {plan.UpToDate.Count} sudah sesuai.");
        foreach (var a in plan.Actions) Console.WriteLine($"  * {a.Describe()}");
        foreach (var o in plan.OffManifest) Console.WriteLine($"  (di luar manifest, dibiarkan) {o.Id} {o.Version}");
        if (!apply)
        {
            if (plan.HasChanges) Console.WriteLine("Preview saja. Tambahkan --yes untuk menerapkan.");
            return 0;
        }
        if (!plan.HasChanges && !plan.RevisionAhead) { Console.WriteLine("Sudah sesuai manifest."); return 0; }
        var progress = new Progress<SyncProgress>(p => Console.WriteLine($"  [{p.Step}/{p.Total}] {p.Message}"));
        var result = await svc.SyncAsync(profile, m, plan, new ThrottledProgress(progress), CancellationToken.None);
        foreach (var d in result.DependenciesAdded) Console.WriteLine($"  + dependensi {d}");
        foreach (var f in result.Failed) Console.WriteLine($"  GAGAL {f}");
        Console.WriteLine(result.Success ? $"Sync selesai: {result.Done.Count} aksi, profil sekarang r{m.Revision}." : $"Sync selesai dengan {result.Failed.Count} kegagalan.");
        return result.Success ? 0 : 1;
    }

    private static int Install(LauncherService svc, CliArgs a)
    {
        if (a.Values.Count == 0) return Usage();
        var profile = svc.GetOrCreateProfile(a.Profile ?? svc.Settings.ActiveProfile);
        foreach (var file in a.Values)
        {
            var entries = svc.InstallLocal(profile, Path.GetFullPath(file));
            foreach (var e in entries)
                Console.WriteLine($"Terpasang: {e.Id} → {string.Join(", ", e.Folders)}");
        }
        return 0;
    }

    private static int Toggle(LauncherService svc, CliArgs a)
    {
        if (a.Values.Count < 3) return Usage();
        var on = a.Values[2].Equals("on", StringComparison.OrdinalIgnoreCase);
        var e = svc.SetEnabled(svc.Profiles.Get(a.Values[0]), a.Values[1], on);
        Console.WriteLine($"{e.Id}: {(e.Enabled ? "aktif" : "nonaktif")}");
        return 0;
    }

    private static int List(LauncherService svc, string profileName)
    {
        var state = svc.Profiles.Get(profileName).LoadState();
        Console.WriteLine($"Profil {profileName}: r{state.SyncedRevision}, {state.Mods.Count} item");
        foreach (var m in state.Mods.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine($"  {(m.Enabled ? "[x]" : "[ ]")} {m.Id} {m.Version} ({m.Kind}, {m.Source}) {string.Join(", ", m.Folders)}");
        return 0;
    }

    private static int CheckLog(LauncherService svc, string profileName)
    {
        var r = svc.CheckLog(svc.Profiles.Get(profileName));
        if (r == null) { Console.WriteLine("LogOutput.log belum ada. Main dulu sekali."); return 1; }
        var rep = r.Report;
        Console.WriteLine($"BepInEx {rep.BepInExVersion} ({rep.Date}), pack {rep.PackVersion}, Valheim {rep.ValheimVersion}");
        Console.WriteLine($"Plugin dimuat: {rep.Loaded.Count}{(rep.PluginsToLoad is { } n ? $" dari {n}" : "")}");
        foreach (var l in rep.Loaded) Console.WriteLine($"  Loading [{l.Name} {l.Version}]");
        Console.WriteLine($"Masalah: {rep.Issues.Count}");
        foreach (var i in rep.Issues) Console.WriteLine($"  {i.Kind}: {i.Message}");
        Console.WriteLine($"Aktif tapi tidak dimuat: {r.EnabledButNotLoaded.Count}");
        foreach (var x in r.EnabledButNotLoaded) Console.WriteLine($"  {x}");
        Console.WriteLine($"Error/Fatal: {rep.TotalErrors} dalam {rep.ErrorGroups.Count} sumber");
        foreach (var g in rep.ErrorGroups)
        {
            Console.WriteLine($"  [{g.Level}] {g.Source} ×{g.Count}");
            foreach (var s in g.Samples) Console.WriteLine($"      {s.Split('\n')[0]}");
        }
        return 0;
    }

    private static async Task<int> ImportR2(LauncherService svc, CliArgs a)
    {
        if (a.Values.Count < 2) return Usage();
        var source = a.Values[0];
        var target = a.Values[1];
        if (svc.Profiles.Exists(target)) { Console.WriteLine($"Profil {target} sudah ada."); return 1; }
        var profile = svc.Profiles.Get(target);
        var progress = new ThrottledProgress(new Progress<SyncProgress>(p => Console.WriteLine($"  {p.Message}")));
        ImportResult result = Directory.Exists(source)
            ? await Task.Run(() => R2Import.ImportFolder(source, profile, progress, CancellationToken.None))
            : await R2Import.ImportR2zAsync(source, profile, svc.Thunderstore, progress, CancellationToken.None);
        Console.WriteLine($"Import selesai ke {target}: {result.Installed.Count} paket, {result.LocalPlugins.Count} plugin lokal ({string.Join(", ", result.LocalPlugins)}), {result.Failed.Count} gagal.");
        foreach (var f in result.Failed) Console.WriteLine($"  GAGAL {f}");
        return result.Failed.Count == 0 ? 0 : 1;
    }

    private static int Shortcut(LauncherService svc, string profileName, string? dir)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Path exe tidak diketahui.");
        var folder = dir == null ? null : Path.GetFullPath(dir);
        if (folder != null) Directory.CreateDirectory(folder);
        Console.WriteLine($"Shortcut dibuat: {svc.CreateDesktopShortcut(profileName, exe, folder)}");
        Console.WriteLine($"Target: \"{exe}\" {LauncherService.ShortcutArguments(profileName)}");
        return 0;
    }

    private static async Task<int> CheckUpdates(LauncherService svc, string profileName)
    {
        if (!svc.Profiles.Exists(profileName)) { Console.WriteLine($"Profil {profileName} tidak ditemukan."); return 1; }
        var profile = svc.Profiles.Get(profileName);
        var fetched = await svc.FetchManifestAsync(CancellationToken.None);
        var service = new UpdateCheckService(Core.Util.Http.Client, svc.Paths, AppInfo.Version);
        var r = await service.CheckAsync(new UpdateCheckRequest(profile, fetched, svc.Settings.AdminMode, Force: true), CancellationToken.None);
        Console.WriteLine($"Profil {profile.Name} ({(r.IsAdmin ? "admin" : "teman")}): {r.Count} update");
        if (r.Manifest is { } m)
        {
            Console.WriteLine($"Manifest r{m.RemoteRevision}, profil r{m.ProfileRevision}{(m.NeedsAttention ? " — perlu Sync" : " — sesuai")}{(m.Notes != null ? $": {m.Notes}" : "")}");
            foreach (var c in m.Changes) Console.WriteLine($"  * {c}");
            foreach (var p in m.PluginChanges) Console.WriteLine($"  * {p.Describe()}");
            foreach (var x in m.Removed) Console.WriteLine($"  - {x} (tidak lagi di manifest)");
        }
        foreach (var t in r.Thunderstore)
            Console.WriteLine($"  Thunderstore: {t.Id} {t.CurrentVersion} → {t.LatestVersion} ({(t.InManifest ? "manifest" : "di luar manifest")}{(t.InManifest && t.CanUpdate ? ", admin bisa update" : "")})");
        if (r.Launcher != null) Console.WriteLine($"Launcher v{r.Launcher.Version} tersedia: {r.Launcher.PageUrl}");
        foreach (var e in r.Errors) Console.WriteLine($"Cek update gagal: {e}");
        return r.Errors.Count == 0 ? 0 : 1;
    }

    private static async Task<int> PublishPreview(LauncherService svc, string profileName)
    {
        var profile = svc.Profiles.Get(profileName);
        var fetched = await svc.FetchManifestAsync(CancellationToken.None);
        if (fetched.Manifest == null || fetched.FromCache) { Console.WriteLine("Manifest live tidak bisa diambil."); return 1; }
        var admin = new AdminPublishService(svc);
        var plan = await admin.PreparePublishAsync(profile, fetched.Manifest, _ => null, CancellationToken.None);
        Console.WriteLine(plan.Describe());
        return 0;
    }
}

/// <summary>Drops progress messages that arrive faster than 4 per second (except step changes).</summary>
internal sealed class ThrottledProgress : IProgress<SyncProgress>
{
    private readonly IProgress<SyncProgress> _inner;
    private DateTime _last = DateTime.MinValue;
    private int _lastStep = -1;

    public ThrottledProgress(IProgress<SyncProgress> inner) => _inner = inner;

    public void Report(SyncProgress value)
    {
        var now = DateTime.UtcNow;
        if (value.Step == _lastStep && now - _last < TimeSpan.FromMilliseconds(250)) return;
        _last = now;
        _lastStep = value.Step;
        _inner.Report(value);
    }
}
