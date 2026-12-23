using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SurabilityLauncher.Cli;
using SurabilityLauncher.Core.Cli;
using SurabilityLauncher.Core;
using SurabilityLauncher.Core.Admin;
using SurabilityLauncher.Core.Import;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Services;
using SurabilityLauncher.Core.Updates;
using SurabilityLauncher.Core.Util;
using SurabilityLauncher.Services;

namespace SurabilityLauncher.ViewModels;

public sealed partial class MainViewModel : ViewModelBase
{
    public const int TabMods = 0, TabConfig = 1, TabLog = 2, TabSearch = 3, TabProfiles = 4, TabSettings = 5, TabAdmin = 6;

    private readonly CliArgs _args;
    private readonly UpdateCheckService _updateService;
    private readonly DispatcherTimer _updateTimer;
    private readonly CancellationTokenSource _lifetime = new();
    private ManifestFetchResult? _lastFetch;
    private int _checkGeneration;
    private bool _started;
    private bool _loadingProfiles;

    public MainViewModel(LauncherService svc, IDialogService dialogs, CliArgs args)
    {
        Svc = svc;
        Dialogs = dialogs;
        _args = args;
        Admin = new AdminPublishService(svc);
        Config = new ConfigEditorViewModel(this);
        LogCheck = new LogCheckViewModel(this);
        Search = new SearchViewModel(this);
        Settings = new SettingsViewModel(this);
        AdminTab = new AdminViewModel(this);
        _selectedTab = TabFromName(args.Tab);
        _updateService = new UpdateCheckService(Http.Client, svc.Paths, AppInfo.Version);
        _updateTimer = new DispatcherTimer { Interval = UpdateCheckInterval };
        _updateTimer.Tick += (_, _) =>
        {
            if (!IsBusy) _ = CheckUpdatesAsync(force: false); // never interrupt a Sync/install; next tick retries
        };
        var (start, warning) = StartProfile(args.GuiProfile);
        ReloadProfiles(start);
        ProfileWarning = warning; // after ReloadProfiles: selecting a profile clears the warning
        _ = StartupAsync();
    }

    public LauncherService Svc { get; }
    public IDialogService Dialogs { get; }
    public AdminPublishService Admin { get; }
    public ConfigEditorViewModel Config { get; }
    public LogCheckViewModel LogCheck { get; }
    public SearchViewModel Search { get; }
    public SettingsViewModel Settings { get; }
    public AdminViewModel AdminTab { get; }

    public string Title => $"{AppInfo.AppName} {AppInfo.Version}";
    public string AppVersion => AppInfo.Version;
    public string DataDir => Svc.Paths.Root;

    public ObservableCollection<string> Profiles { get; } = new();
    public ObservableCollection<ModItemViewModel> ManifestMods { get; } = new();
    public ObservableCollection<ModItemViewModel> OffManifestMods { get; } = new();
    public ObservableCollection<string> ManifestChangeLines { get; } = new();
    public ObservableCollection<ThunderstoreUpdateItem> ThunderstoreUpdates { get; } = new();

    public static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromMinutes(30);

    [ObservableProperty] private string? _selectedProfile;
    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private SyncManifest? _manifest;
    [ObservableProperty] private string _manifestStatus = "Memeriksa manifest…";
    [ObservableProperty] private bool _updateAvailable;
    [ObservableProperty] private string _updateBadge = "";
    [ObservableProperty] private LauncherRelease? _newAppVersion;
    [ObservableProperty] private UpdateReport? _updates;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(UpdateCheckStatus))] private string _updateCheckStatusFull = "";

    /// <summary>Status bar text, kept short (the bar does not trim it); the full text is the tooltip.</summary>
    public string UpdateCheckStatus => UpdateCheckStatusFull.Length <= 110 ? UpdateCheckStatusFull : UpdateCheckStatusFull[..107] + "…";
    [ObservableProperty] private string? _profileWarning;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Siap.";
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _progressIndeterminate = true;
    [ObservableProperty] private string _manifestCountText = "";
    [ObservableProperty] private string _offManifestCountText = "";
    [ObservableProperty] private bool _isAdmin;

    public bool HasNewAppVersion => NewAppVersion != null;
    public string NewAppVersionText => NewAppVersion == null ? "" : $"Launcher v{NewAppVersion.Version} tersedia (kamu pakai v{AppInfo.Version}).";

    partial void OnNewAppVersionChanged(LauncherRelease? value)
    {
        OnPropertyChanged(nameof(HasNewAppVersion));
        OnPropertyChanged(nameof(NewAppVersionText));
    }

    public bool HasProfileWarning => ProfileWarning != null;
    partial void OnProfileWarningChanged(string? value) => OnPropertyChanged(nameof(HasProfileWarning));

    // ---- Update banners (filled from UpdateReport) ----
    public bool HasManifestBanner => Updates?.Manifest?.NeedsAttention == true;
    public string ManifestBannerTitle
    {
        get
        {
            var m = Updates?.Manifest;
            if (m == null) return "";
            return m.IsBehind
                ? $"Manifest r{m.RemoteRevision} tersedia — profil {SelectedProfile} masih r{m.ProfileRevision}"
                : $"Profil {SelectedProfile} belum lengkap dibanding manifest r{m.RemoteRevision}";
        }
    }
    public string? ManifestBannerNotes => Updates?.Manifest?.Notes;
    public bool HasManifestBannerNotes => !string.IsNullOrEmpty(ManifestBannerNotes);
    public bool HasThunderstoreUpdates => ThunderstoreUpdates.Count > 0;
    public string ThunderstoreHeader => IsAdmin
        ? $"Update di Thunderstore ({ThunderstoreUpdates.Count})"
        : $"Versi baru di Thunderstore ({ThunderstoreUpdates.Count})";
    public string ThunderstoreHint => IsAdmin
        ? "Admin: Update (semua) memasang versi baru di profil admin saja. Lalu update server, Siapkan publish, Ya, publish."
        : "Mod dari manifest tetap di versi server (versi lain ditolak server). Mod tambahanmu boleh di-update manual.";
    /// <summary>Admin: manifest mods behind Thunderstore that "Update semua" would install.</summary>
    public IReadOnlyList<ThunderstoreUpdateItem> AdminManifestUpdates => ThunderstoreUpdates.Where(u => u.InManifest && u.CanUpdate).ToList();
    public bool CanUpdateAll => IsAdmin && AdminManifestUpdates.Count > 0;
    public string UpdateAllText => $"Update semua ({AdminManifestUpdates.Count})";
    public int UpdateCount => Updates?.Count ?? 0;
    public bool HasUpdateCount => UpdateCount > 0;

    partial void OnUpdatesChanged(UpdateReport? value)
    {
        ManifestChangeLines.Clear();
        ThunderstoreUpdates.Clear();
        if (value?.Manifest is { } m)
        {
            foreach (var c in m.Changes) ManifestChangeLines.Add("• " + c);
            foreach (var p in m.PluginChanges) ManifestChangeLines.Add("• " + p.Describe());
            foreach (var r in m.Removed) ManifestChangeLines.Add($"• {r}: tidak lagi di manifest (dibiarkan di profil, hapus manual kalau perlu)");
        }
        if (value != null)
            foreach (var u in value.Thunderstore) ThunderstoreUpdates.Add(new ThunderstoreUpdateItem(this, u, value.IsAdmin));
        NewAppVersion = value?.Launcher;
        foreach (var name in new[]
                 {
                     nameof(HasManifestBanner), nameof(ManifestBannerTitle), nameof(ManifestBannerNotes), nameof(HasManifestBannerNotes),
                     nameof(HasThunderstoreUpdates), nameof(ThunderstoreHeader), nameof(ThunderstoreHint), nameof(UpdateCount), nameof(HasUpdateCount),
                     nameof(AdminManifestUpdates), nameof(CanUpdateAll), nameof(UpdateAllText),
                 })
            OnPropertyChanged(name);
    }

    partial void OnIsAdminChanged(bool value)
    {
        OnPropertyChanged(nameof(ThunderstoreHeader));
        OnPropertyChanged(nameof(ThunderstoreHint));
        OnPropertyChanged(nameof(CanUpdateAll));
        if (Updates != null) _ = CheckUpdatesAsync(force: false, refetchManifest: false);
    }

    public Profile? CurrentProfile => SelectedProfile != null && ProfileManager.IsValidName(SelectedProfile) ? Svc.GetOrCreateProfile(SelectedProfile) : null;

    private static int TabFromName(string? name) => name?.ToLowerInvariant() switch
    {
        "config" => TabConfig,
        "log" => TabLog,
        "search" or "cari" => TabSearch,
        "profiles" or "profil" => TabProfiles,
        "settings" or "pengaturan" => TabSettings,
        "admin" => TabAdmin,
        _ => TabMods,
    };

    /// <summary>Profile to open with: <c>--profile</c> when it exists, else the active one plus a warning to show.</summary>
    private (string Name, string? Warning) StartProfile(string? requested)
    {
        var active = Svc.Settings.ActiveProfile;
        if (requested == null) return (active, null);
        var match = Svc.Profiles.List().FirstOrDefault(p => string.Equals(p, requested, StringComparison.OrdinalIgnoreCase));
        if (match != null) return (match, null);
        AppLog.Warn($"--profile {requested}: not found, opened {active}");
        return (active, $"Profil \"{requested}\" tidak ditemukan, jadi profil {active} yang dibuka. " +
                        "Kalau profilnya sudah diganti nama atau dihapus, buat ulang shortcut-nya dari tab Profil.");
    }

    private async Task StartupAsync()
    {
        IsAdmin = Svc.Settings.AdminMode;
        _started = true;
        await CheckUpdatesAsync(force: false);
        _updateTimer.Start();
        if (SelectedTab == TabLog) LogCheck.Refresh();
        if (SelectedTab == TabConfig)
        {
            Config.Reload();
            if (_args.Select != null) Config.SelectedFile = Config.Files.FirstOrDefault(f => f.Equals(_args.Select, StringComparison.OrdinalIgnoreCase));
        }
        if (_args.GuiInstall.Count > 0) await InstallFilesAsync(_args.GuiInstall);
        if (_args.ShowSyncPreview) await SyncAsync();
        if (_args.ShowPublishPreview) await AdminTab.PreparePublishCommand.ExecuteAsync(null);
    }

    /// <summary>
    /// Fetches the manifest (unless <paramref name="refetchManifest"/> is false) and rebuilds the update report.
    /// Runs off the UI thread; errors only reach the small status line. A newer call supersedes an older one.
    /// </summary>
    public async Task CheckUpdatesAsync(bool force, bool refetchManifest = true)
    {
        var profile = CurrentProfile;
        if (profile == null || !_started || _lifetime.IsCancellationRequested) return;
        var generation = ++_checkGeneration;
        UpdateCheckStatusFull = "Memeriksa update…";
        try
        {
            if (refetchManifest || _lastFetch == null) await FetchManifestAsync();
            var request = new UpdateCheckRequest(profile, _lastFetch, Svc.Settings.AdminMode, force);
            var report = await Task.Run(() => _updateService.CheckAsync(request, _lifetime.Token));
            if (generation != _checkGeneration || !string.Equals(profile.Name, SelectedProfile, StringComparison.OrdinalIgnoreCase)) return;
            Updates = report;
            var when = report.CheckedAt == default ? "" : report.CheckedAt.ToLocalTime().ToString("HH:mm");
            UpdateCheckStatusFull = report.Errors.Count > 0
                ? $"Cek update gagal: {string.Join("; ", report.Errors)}"
                : $"Cek update {when}{(report.FromCache ? " (cache)" : "")} · otomatis tiap 30 menit";
            if (report.Count > 0) AppLog.Info($"Update check {profile.Name}: manifest {(report.Manifest?.NeedsAttention == true ? $"r{report.Manifest.RemoteRevision}" : "ok")}, " +
                                              $"{report.Manifest?.PluginChanges.Count ?? 0} plugin, {report.Thunderstore.Count} Thunderstore, launcher {report.Launcher?.Version ?? "-"}");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLog.Error("Update check failed", ex);
            if (generation == _checkGeneration) UpdateCheckStatusFull = $"Cek update gagal: {ex.Message}";
        }
    }

    /// <summary>Window closed: stop the periodic check and cancel any running one.</summary>
    public void Shutdown()
    {
        _updateTimer.Stop();
        _lifetime.Cancel();
    }

    [RelayCommand]
    private void OpenNewVersion()
    {
        if (NewAppVersion != null) Dialogs.OpenUrl(NewAppVersion.PageUrl);
    }

    [RelayCommand]
    private void DownloadNewVersion()
    {
        if (NewAppVersion != null) Dialogs.OpenUrl(NewAppVersion.ExeUrl ?? NewAppVersion.PageUrl);
    }

    /// <summary>
    /// Re-checks an item against the profile and manifest on screen right now (the list may be older): friends only for
    /// off-manifest mods, an admin also for manifest mods. Null = fine, else the reason.
    /// </summary>
    private string? WhyNotUpdatable(Profile profile, ThunderstoreUpdateItem item)
    {
        var entry = profile.LoadState().Find(item.Id);
        if (!string.Equals(Updates?.ProfileName, profile.Name, StringComparison.OrdinalIgnoreCase) || entry == null || Manifest == null)
            return $"{item.Id} tidak ada di profil {profile.Name} (atau manifest belum diambil). Klik Cek update.";
        var pinned = Manifest.Mods.Any(m => string.Equals(m.Package, item.Id, StringComparison.OrdinalIgnoreCase)) || entry.Source == ModSource.Manifest;
        if (pinned && !(Svc.Settings.AdminMode && Updates?.IsAdmin == true))
            return $"{item.Id} ada di manifest: versinya mengikuti server, menunggu admin.";
        return null;
    }

    public async Task UpdateThunderstoreModAsync(ThunderstoreUpdateItem item)
    {
        var profile = CurrentProfile;
        if (profile == null || !item.CanUpdate || !PackageRef.TryParse(item.Id, out var pkg)) return;
        if (IsBusy)
        {
            await Dialogs.InfoAsync("Update mod", "Sedang ada proses lain. Tunggu sampai selesai.");
            return;
        }
        if (WhyNotUpdatable(profile, item) is { } why)
        {
            await Dialogs.InfoAsync("Update mod", why);
            return;
        }
        if (Svc.Platform.IsProcessRunning("valheim"))
        {
            await Dialogs.InfoAsync("Update mod", "Tutup Valheim dulu sebelum meng-update mod.");
            return;
        }
        var msg = item.InManifest
            ? $"Update {item.Id} {item.Current} → {item.Latest} di profil admin {profile.Name}? Teman baru dapat setelah kamu update server dan publish manifest. " +
              "Dependensi yang belum ada ikut dipasang. Config tetap."
            : $"Update {item.Id} {item.Current} → {item.Latest} di profil {profile.Name}? Hanya mod ini; dependensi yang belum ada ikut dipasang. Config tetap.";
        if (!await Dialogs.ConfirmAsync("Update mod", msg, null, "Update"))
            return;
        await RunBusyAsync($"Update {item.Id}…", async () =>
        {
            await Task.Run(() => Svc.InstallFromThunderstoreAsync(profile, pkg with { Version = item.Latest }, null, CancellationToken.None));
            AppLog.Info($"Updated {item.Id} {item.Current} -> {item.Latest} in {profile.Name}{(item.InManifest ? " (manifest mod, admin)" : "")}");
            RebuildModList();
            AdminTab.Reload();
            SetStatus($"{item.Id} di-update ke {item.Latest}.");
        });
        await CheckUpdatesAsync(force: false, refetchManifest: false);
    }

    /// <summary>Admin: installs the latest Thunderstore version of every manifest mod behind it, into the admin profile.</summary>
    [RelayCommand]
    private async Task UpdateAllAsync()
    {
        var profile = CurrentProfile;
        var items = AdminManifestUpdates;
        if (profile == null || items.Count == 0 || !Svc.Settings.AdminMode) return;
        if (IsBusy)
        {
            await Dialogs.InfoAsync("Update semua", "Sedang ada proses lain. Tunggu sampai selesai.");
            return;
        }
        if (items.Select(i => WhyNotUpdatable(profile, i)).FirstOrDefault(w => w != null) is { } why)
        {
            await Dialogs.InfoAsync("Update semua", why);
            return;
        }
        if (Svc.Platform.IsProcessRunning("valheim"))
        {
            await Dialogs.InfoAsync("Update semua", "Tutup Valheim dulu sebelum meng-update mod.");
            return;
        }
        var details = string.Join("\n", items.Select(i => $"• {i.Id} {i.Current} → {i.Latest}"));
        if (!await Dialogs.ConfirmAsync("Update semua",
                $"Update {items.Count} mod manifest ke versi terbaru Thunderstore di profil admin {profile.Name}? " +
                "Teman baru dapat setelah kamu update server dan publish manifest. Config tetap.",
                details, "Update semua"))
            return;
        var failed = new List<string>();
        await RunBusyAsync("Update semua…", async () =>
        {
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                SetStatus($"[{i + 1}/{items.Count}] Update {item.Id} → {item.Latest}…", (double)i / items.Count);
                try
                {
                    var pkg = PackageRef.Parse(item.Id) with { Version = item.Latest };
                    await Task.Run(() => Svc.InstallFromThunderstoreAsync(profile, pkg, null, CancellationToken.None));
                    AppLog.Info($"Updated {item.Id} {item.Current} -> {item.Latest} in {profile.Name} (update all, admin)");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    AppLog.Error($"Update {item.Id}", ex);
                    failed.Add($"{item.Id}: {ex.Message}");
                }
            }
            RebuildModList();
            AdminTab.Reload();
            SetStatus(failed.Count == 0 ? $"{items.Count} mod di-update. Belum dipublish." : $"{items.Count - failed.Count}/{items.Count} mod di-update.");
        });
        if (failed.Count > 0) await Dialogs.InfoAsync("Update semua", "Sebagian gagal:", string.Join("\n", failed));
        await CheckUpdatesAsync(force: false, refetchManifest: false);
    }

    public void ReloadProfiles(string? select)
    {
        _loadingProfiles = true;
        Profiles.Clear();
        foreach (var p in Svc.Profiles.List()) Profiles.Add(p);
        var name = select ?? AppInfo.DefaultProfileName;
        if (!Profiles.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            Svc.Profiles.Create(name);
            Profiles.Add(name);
        }
        _loadingProfiles = false;
        SelectedProfile = Profiles.First(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
        RebuildModList();
    }

    partial void OnSelectedProfileChanged(string? value)
    {
        if (_loadingProfiles || value == null) return;
        Svc.Settings.ActiveProfile = value;
        Svc.SaveSettings();
        RebuildModList();
        Config.Reload();
        if (SelectedTab == TabLog) LogCheck.Refresh();
        AdminTab.Reload();
        ProfileWarning = null;
        Updates = null; // never show (or act on) the previous profile's list
        _ = CheckUpdatesAsync(force: false, refetchManifest: false);
    }

    partial void OnSelectedTabChanged(int value)
    {
        if (value == TabLog) LogCheck.Refresh();
        if (value == TabConfig) Config.Reload();
        if (value == TabAdmin) AdminTab.Reload();
    }

    /// <summary>"Cek update": everything, bypassing the 30-minute cache.</summary>
    [RelayCommand]
    private Task RefreshAsync() => CheckUpdatesAsync(force: true);

    private async Task FetchManifestAsync()
    {
        var quiet = IsBusy; // a Sync/install owns the status bar and the mod list right now
        if (!quiet) SetStatus("Memeriksa manifest…");
        var fetched = await Svc.FetchManifestAsync(CancellationToken.None);
        _lastFetch = fetched;
        Manifest = fetched.Manifest;
        if (Manifest == null)
            ManifestStatus = $"Manifest tidak bisa diambil (offline?): {fetched.Error}";
        else
        {
            var when = DateTimeOffset.TryParse(Manifest.UpdatedAt, out var t) ? t.ToLocalTime().ToString("d MMM yyyy HH:mm") : Manifest.UpdatedAt;
            ManifestStatus = $"Manifest {Manifest.Name} r{Manifest.Revision} · {when}{(fetched.FromCache ? " · OFFLINE (cache)" : "")} — {Manifest.Notes}";
        }
        if (quiet) return;
        RebuildModList();
        if (Svc.Settings.AdminMode) AdminTab.Reload(); // pending-publish banner depends on the live manifest
        SetStatus(Manifest == null ? "Offline: manifest belum pernah diambil." : "Siap.");
    }

    public void RebuildModList()
    {
        ManifestMods.Clear();
        OffManifestMods.Clear();
        var profile = CurrentProfile;
        if (profile == null) return;
        var state = profile.LoadState();
        var m = Manifest;
        var admin = Svc.Settings.AdminMode;
        var live = m ?? new SyncManifest();

        if (m != null)
        {
            var bep = state.BepInEx;
            var plan = SyncPlanner.Plan(m, state, profile);
            // Admin: versions ahead of the manifest are unpublished local updates, not something Sync should "fix".
            UpdateAvailable = plan.NeedsSync(admin);
            UpdateBadge = plan.RevisionAhead ? $"Ada update r{m.Revision}" : UpdateAvailable ? "Belum lengkap" : "";
            var pending = admin ? ManifestPublisher.PendingVersionChanges(state, m).ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase) : new();
            PendingChange? Pending(string id) => pending.TryGetValue(id, out var c) ? c : null;

            ManifestMods.Add(new ModItemViewModel(this, m.Bepinex.Package, bep, m.Bepinex.Version, true, false, true) { PendingPublish = Pending(m.Bepinex.Package) });
            foreach (var mod in m.Mods.OrderBy(x => x.Package, StringComparer.OrdinalIgnoreCase))
            {
                var e = state.Find(mod.Package);
                ManifestMods.Add(new ModItemViewModel(this, mod.Package, e, mod.Version, true, admin, e == null || ManifestPublisher.EffectivePublish(e, live))
                    { PendingPublish = Pending(mod.Package) });
            }
            foreach (var p in m.Plugins.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                var e = state.Find(p.Name);
                ManifestMods.Add(new ModItemViewModel(this, p.Name, e, p.Version, true, admin, e == null || ManifestPublisher.EffectivePublish(e, live))
                    { PendingPublish = Pending(p.Name) });
            }
            foreach (var e in SyncPlanner.OffManifest(m, state).OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase))
                OffManifestMods.Add(new ModItemViewModel(this, e.Id, e, null, false, admin, ManifestPublisher.EffectivePublish(e, live)));
        }
        else
        {
            UpdateAvailable = false;
            foreach (var e in state.Mods.OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase))
                OffManifestMods.Add(new ModItemViewModel(this, e.Id, e, null, false, admin, ManifestPublisher.EffectivePublish(e, live)));
        }
        var installed = ManifestMods.Count(x => x.Entry != null);
        ManifestCountText = $"Mod dari manifest ({installed}/{ManifestMods.Count} terpasang)";
        OffManifestCountText = $"Di luar manifest ({OffManifestMods.Count})";
    }

    public void SetStatus(string text, double? fraction = null)
    {
        StatusText = text;
        ProgressIndeterminate = fraction == null;
        if (fraction != null) ProgressValue = fraction.Value;
    }

    /// <summary>Runs a long operation with the busy bar; errors end up in a dialog and the log.</summary>
    public async Task RunBusyAsync(string label, Func<Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        SetStatus(label);
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            AppLog.Error(label, ex);
            SetStatus($"Gagal: {ex.Message}");
            await Dialogs.InfoAsync("Gagal", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SyncAsync()
    {
        var profile = CurrentProfile;
        if (profile == null) return;
        if (Manifest == null) await FetchManifestAsync();
        var m = Manifest;
        if (m == null)
        {
            await Dialogs.InfoAsync("Sync", "Manifest belum bisa diambil. Cek koneksi internet lalu klik Cek update.");
            return;
        }
        if (Svc.Platform.IsProcessRunning("valheim"))
        {
            await Dialogs.InfoAsync("Sync", "Tutup Valheim dulu sebelum Sync.");
            return;
        }
        var plan = Svc.Plan(profile, m);
        if (!plan.HasChanges)
        {
            if (plan.RevisionAhead)
            {
                var st = profile.LoadState();
                st.SyncedRevision = m.Revision;
                st.SyncedAt = DateTimeOffset.Now;
                profile.SaveState(st);
                RebuildModList();
                _ = CheckUpdatesAsync(force: false, refetchManifest: false);
            }
            await Dialogs.InfoAsync("Sync", $"Profil {profile.Name} sudah sama dengan manifest r{m.Revision}.");
            return;
        }
        var details = string.Join("\n", plan.Actions.Select(a => "• " + a.Describe()));
        var downgrades = plan.Actions.Where(SyncPlan.IsAheadOfManifest).ToList();
        if (Svc.Settings.AdminMode && downgrades.Count > 0)
            details = "⚠ Sync menurunkan versi yang belum dipublish (kembali ke manifest r" + m.Revision + "):\n" +
                      string.Join("\n", downgrades.Select(a => $"  {a.Id} {a.FromVersion} → {a.ToVersion}")) +
                      "\nBatal kalau mau publish versi lokal ini dulu.\n\n" + details;
        if (plan.OffManifest.Count > 0)
            details += "\n\nTidak disentuh (di luar manifest):\n" + string.Join("\n", plan.OffManifest.Select(o => $"  {o.Id} {o.Version}"));
        var big = plan.Actions.Any(a => a.Id.Contains("PathOfValheiman", StringComparison.OrdinalIgnoreCase) && a.Kind is SyncActionKind.InstallMod or SyncActionKind.UpdateMod);
        var msg = $"Sync profil {profile.Name} ke manifest r{m.Revision}: {plan.Actions.Count} perubahan.{(big ? " Path of Valheiman ±180 MB, tunggu sampai selesai." : "")}";
        if (!await Dialogs.ConfirmAsync("Preview Sync", msg, details, "Terapkan Sync")) return;

        await RunBusyAsync("Sync…", async () =>
        {
            var progress = new Progress<SyncProgress>(p => SetStatus($"[{p.Step}/{p.Total}] {p.Message}", p.Fraction));
            var result = await Task.Run(() => Svc.SyncAsync(profile, m, plan, progress, CancellationToken.None));
            RebuildModList();
            var summary = result.Success
                ? $"Sync selesai: {result.Done.Count} perubahan diterapkan."
                : $"Sync selesai dengan {result.Failed.Count} kegagalan.";
            SetStatus(summary);
            var extra = result.DependenciesAdded.Select(d => "+ dependensi " + d).Concat(result.Failed.Select(f => "GAGAL " + f)).ToList();
            await Dialogs.InfoAsync("Sync", summary, extra.Count > 0 ? string.Join("\n", extra) : null);
        });
        await CheckUpdatesAsync(force: false, refetchManifest: false);
    }

    [RelayCommand]
    private async Task PlayAsync()
    {
        var profile = CurrentProfile;
        if (profile == null) return;
        if (Manifest != null)
        {
            // Warn, don't block: the server rejects clients whose mod versions differ from its own.
            var plan = Svc.Plan(profile, Manifest);
            if (plan.NeedsSync(Svc.Settings.AdminMode)) // the Sync preview warns about downgrading unpublished admin updates
            {
                var msg = plan.RevisionAhead
                    ? $"Manifest belum di-sync (profil r{plan.SyncedRevision}, manifest r{plan.ManifestRevision}). Server menolak versi mod yang beda."
                    : $"Profil {profile.Name} belum sama dengan manifest r{plan.ManifestRevision}. Server menolak versi mod yang beda.";
                var details = plan.Actions.Count > 0 ? string.Join("\n", plan.Actions.Select(a => "• " + a.Describe())) : null;
                var choice = await Dialogs.ChoiceAsync("Belum sinkron", msg, details, "Sync dulu", "Tetap main", "Batal");
                if (choice == 0)
                {
                    await SyncAsync();
                    return;
                }
                if (choice != 1) return;
            }
        }
        string? problem = null;
        await RunBusyAsync("Menjalankan Valheim…", async () =>
        {
            var progress = new Progress<string>(s => SetStatus(s));
            problem = await Task.Run(() => Svc.PlayModdedAsync(profile, progress, CancellationToken.None));
        });
        if (problem != null) await Dialogs.InfoAsync("Tidak bisa main", problem);
        else SetStatus($"Valheim dijalankan lewat Steam dengan profil {profile.Name}. Setelah main, cek tab Cek log.");
    }

    [RelayCommand]
    private async Task PlayVanillaAsync()
    {
        var problem = Svc.PlayVanilla();
        if (problem != null) await Dialogs.InfoAsync("Tidak bisa main", problem);
        else SetStatus("Valheim vanilla dijalankan lewat Steam.");
    }

    public void ToggleMod(ModItemViewModel item, bool enabled)
    {
        var profile = CurrentProfile;
        if (profile == null || item.Entry == null) return;
        try
        {
            if (Svc.Platform.IsProcessRunning("valheim")) throw new InvalidOperationException("Tutup Valheim dulu sebelum mengubah mod.");
            Svc.SetEnabled(profile, item.Entry.Id, enabled);
            SetStatus($"{item.Name} {(enabled ? "diaktifkan" : "dinonaktifkan")}.");
            Dispatcher.UIThread.Post(RebuildModList);
        }
        catch (Exception ex)
        {
            item.Revert(!enabled);
            SetStatus($"Gagal: {ex.Message}");
            _ = Dialogs.InfoAsync("Gagal", ex.Message);
        }
    }

    public void SetPublish(ModItemViewModel item, bool publish)
    {
        var profile = CurrentProfile;
        if (profile == null || item.Entry == null) return;
        try
        {
            Svc.SetPublish(profile, item.Entry.Id, publish);
            SetStatus($"{item.Name}: {(publish ? "Publish" : "Pribadi")}");
        }
        catch (Exception ex)
        {
            SetStatus($"Gagal: {ex.Message}");
        }
    }

    public async Task RemoveModAsync(ModItemViewModel item)
    {
        var profile = CurrentProfile;
        if (profile == null || item.Entry == null) return;
        if (!await Dialogs.ConfirmAsync("Hapus mod", $"Hapus {item.Name} dari profil {profile.Name}? Folder mod-nya akan dihapus (config tetap).", null, "Hapus", danger: true))
            return;
        try
        {
            Svc.Remove(profile, item.Entry.Id);
            SetStatus($"{item.Name} dihapus.");
        }
        catch (Exception ex)
        {
            await Dialogs.InfoAsync("Gagal", ex.Message);
        }
        RebuildModList();
    }

    [RelayCommand]
    private async Task InstallFileAsync()
    {
        var files = await Dialogs.PickFilesAsync("Pilih plugin (.zip / .dll)", true, "*.zip", "*.dll");
        if (files.Count > 0) await InstallFilesAsync(files);
    }

    public async Task InstallFilesAsync(IReadOnlyList<string> files)
    {
        var profile = CurrentProfile;
        if (profile == null) return;
        var ok = new List<string>();
        var failed = new List<string>();
        foreach (var f in files)
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext is not (".zip" or ".dll"))
            {
                failed.Add($"{Path.GetFileName(f)}: hanya .zip atau .dll");
                continue;
            }
            try
            {
                foreach (var e in Svc.InstallLocal(profile, f))
                    ok.Add($"{Path.GetFileName(f)} → {string.Join(", ", e.Folders.Select(x => x.Replace('/', '\\')))}");
            }
            catch (Exception ex)
            {
                AppLog.Error($"Install {f}", ex);
                failed.Add($"{Path.GetFileName(f)}: {ex.Message}");
            }
        }
        RebuildModList();
        SetStatus(ok.Count > 0 ? $"{ok.Count} plugin terpasang di {profile.Name}." : "Tidak ada plugin yang terpasang.");
        await Dialogs.InfoAsync("Pasang plugin", failed.Count == 0 ? $"Terpasang di profil {profile.Name}:" : "Selesai, sebagian gagal:",
            string.Join("\n", ok.Concat(failed.Select(x => "GAGAL " + x))));
    }

    [RelayCommand]
    private void OpenProfileFolder()
    {
        if (CurrentProfile is { } p) Svc.Platform.OpenPath(p.Root);
    }

    [RelayCommand]
    private void OpenLogFile()
    {
        if (CurrentProfile is { } p && File.Exists(p.LogOutputFile)) Svc.Platform.OpenPath(p.LogOutputFile);
        else SetStatus("LogOutput.log belum ada. Main dulu sekali.");
    }

    [RelayCommand]
    private async Task CopyDiagnosticsAsync()
    {
        if (CurrentProfile is not { } p) return;
        await Dialogs.SetClipboardAsync(Svc.Diagnostics(p, Manifest));
        SetStatus("Diagnosa disalin ke clipboard. Tempel di chat untuk minta bantuan.");
    }

    [RelayCommand]
    private async Task CreateShortcutAsync()
    {
        var name = SelectedProfile ?? AppInfo.DefaultProfileName;
        try
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Path exe tidak diketahui.");
            var lnk = Svc.CreateDesktopShortcut(name, exe);
            await Dialogs.InfoAsync("Shortcut", $"Shortcut dibuat: {lnk}\n\nKalau file exe dipindah, buat ulang shortcut-nya.");
        }
        catch (Exception ex)
        {
            await Dialogs.InfoAsync("Gagal", ex.Message);
        }
    }

    [RelayCommand]
    private async Task NewProfileAsync()
    {
        var name = await Dialogs.PromptAsync("Profil baru", "Nama profil:", "");
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        if (!ProfileManager.IsValidName(name)) { await Dialogs.InfoAsync("Profil baru", "Nama profil tidak valid."); return; }
        if (Svc.Profiles.Exists(name)) { await Dialogs.InfoAsync("Profil baru", "Profil itu sudah ada."); return; }
        Svc.Profiles.Create(name);
        ReloadProfiles(name);
    }

    [RelayCommand]
    private async Task DeleteProfileAsync()
    {
        var name = SelectedProfile;
        if (name == null) return;
        if (Profiles.Count <= 1) { await Dialogs.InfoAsync("Hapus profil", "Minimal harus ada satu profil."); return; }
        if (!await Dialogs.ConfirmAsync("Hapus profil", $"Hapus profil {name} beserta semua mod, config dan log di dalamnya? Tidak bisa dibatalkan.", null, "Hapus profil", danger: true))
            return;
        Svc.Profiles.Delete(name);
        ReloadProfiles(Profiles.FirstOrDefault(p => p != name));
    }

    [RelayCommand]
    private async Task ImportR2zAsync()
    {
        var files = await Dialogs.PickFilesAsync("Pilih file .r2z", false, "*.r2z");
        if (files.Count == 0) return;
        await ImportAsync(files[0], isFolder: false);
    }

    [RelayCommand]
    private async Task ImportR2FolderAsync()
    {
        var folder = await Dialogs.PickFolderAsync("Pilih folder profil r2modman (yang berisi mods.yml)");
        if (folder == null) return;
        await ImportAsync(folder, isFolder: true);
    }

    private async Task ImportAsync(string source, bool isFolder)
    {
        var suggested = isFolder ? Path.GetFileName(source.TrimEnd('\\', '/')) : Path.GetFileNameWithoutExtension(source);
        var name = await Dialogs.PromptAsync("Import r2modman", "Nama profil baru untuk hasil import:", $"{suggested}-import");
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        if (!ProfileManager.IsValidName(name) || Svc.Profiles.Exists(name))
        {
            await Dialogs.InfoAsync("Import", "Nama profil tidak valid atau sudah dipakai.");
            return;
        }
        var profile = Svc.Profiles.Get(name);
        await RunBusyAsync("Import r2modman…", async () =>
        {
            var progress = new ThrottledProgress(new Progress<SyncProgress>(p => SetStatus(p.Message, p.Fraction)));
            ImportResult result;
            if (isFolder)
            {
                var size = R2Import.FolderImportSize(source);
                if (!await Dialogs.ConfirmAsync("Import folder", $"Salin profil r2modman ({Core.Manifest.SyncExecutor.FormatBytes(size)}) ke profil {name}? Folder r2modman hanya dibaca.", null, "Import"))
                    return;
                result = await Task.Run(() => R2Import.ImportFolder(source, profile, progress, CancellationToken.None));
            }
            else
            {
                result = await R2Import.ImportR2zAsync(source, profile, Svc.Thunderstore, progress, CancellationToken.None);
            }
            ReloadProfiles(name);
            SetStatus($"Import selesai: {result.Installed.Count} paket, {result.LocalPlugins.Count} plugin lokal.");
            await Dialogs.InfoAsync("Import selesai",
                $"Profil {name}: {result.Installed.Count} paket, {result.LocalPlugins.Count} plugin lokal, {result.Failed.Count} gagal.",
                result.Failed.Count > 0 ? string.Join("\n", result.Failed) : null);
        });
    }
}
