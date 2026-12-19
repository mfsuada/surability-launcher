using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SurabilityLauncher.Cli;
using SurabilityLauncher.Core;
using SurabilityLauncher.Core.Admin;
using SurabilityLauncher.Core.Import;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Services;
using SurabilityLauncher.Core.Updates;
using SurabilityLauncher.Services;

namespace SurabilityLauncher.ViewModels;

public sealed partial class MainViewModel : ViewModelBase
{
    public const int TabMods = 0, TabConfig = 1, TabLog = 2, TabSearch = 3, TabProfiles = 4, TabSettings = 5, TabAdmin = 6;

    private readonly CliArgs _args;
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
        ReloadProfiles(args.Profile != null && ProfileManager.IsValidName(args.Profile) ? args.Profile : svc.Settings.ActiveProfile);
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

    [ObservableProperty] private string? _selectedProfile;
    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private SyncManifest? _manifest;
    [ObservableProperty] private string _manifestStatus = "Memeriksa manifest…";
    [ObservableProperty] private bool _updateAvailable;
    [ObservableProperty] private string _updateBadge = "";
    [ObservableProperty] private AppUpdate? _newAppVersion;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Siap.";
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _progressIndeterminate = true;
    [ObservableProperty] private string _manifestCountText = "";
    [ObservableProperty] private string _offManifestCountText = "";
    [ObservableProperty] private bool _isAdmin;

    public bool HasNewAppVersion => NewAppVersion != null;
    public string NewAppVersionText => NewAppVersion == null ? "" : $"Versi baru Surability Launcher tersedia: {NewAppVersion.Version}";

    partial void OnNewAppVersionChanged(AppUpdate? value)
    {
        OnPropertyChanged(nameof(HasNewAppVersion));
        OnPropertyChanged(nameof(NewAppVersionText));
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

    private async Task StartupAsync()
    {
        IsAdmin = Svc.Settings.AdminMode;
        await RefreshAsync();
        _ = CheckAppUpdateAsync();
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

    private async Task CheckAppUpdateAsync() => NewAppVersion = await ReleaseChecker.CheckAsync(AppInfo.Version, CancellationToken.None);

    [RelayCommand]
    private void OpenNewVersion()
    {
        if (NewAppVersion != null) Dialogs.OpenUrl(NewAppVersion.Url);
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
    }

    partial void OnSelectedTabChanged(int value)
    {
        if (value == TabLog) LogCheck.Refresh();
        if (value == TabConfig) Config.Reload();
        if (value == TabAdmin) AdminTab.Reload();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        SetStatus("Memeriksa manifest…");
        var fetched = await Svc.FetchManifestAsync(CancellationToken.None);
        Manifest = fetched.Manifest;
        if (Manifest == null)
            ManifestStatus = $"Manifest tidak bisa diambil (offline?): {fetched.Error}";
        else
        {
            var when = DateTimeOffset.TryParse(Manifest.UpdatedAt, out var t) ? t.ToLocalTime().ToString("d MMM yyyy HH:mm") : Manifest.UpdatedAt;
            ManifestStatus = $"Manifest {Manifest.Name} r{Manifest.Revision} · {when}{(fetched.FromCache ? " · OFFLINE (cache)" : "")} — {Manifest.Notes}";
        }
        RebuildModList();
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
            ManifestMods.Add(new ModItemViewModel(this, m.Bepinex.Package, bep, m.Bepinex.Version, true, false, true));
            foreach (var mod in m.Mods.OrderBy(x => x.Package, StringComparer.OrdinalIgnoreCase))
            {
                var e = state.Find(mod.Package);
                ManifestMods.Add(new ModItemViewModel(this, mod.Package, e, mod.Version, true, admin, e == null || ManifestPublisher.EffectivePublish(e, live)));
            }
            foreach (var p in m.Plugins.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                var e = state.Find(p.Name);
                ManifestMods.Add(new ModItemViewModel(this, p.Name, e, p.Version, true, admin, e == null || ManifestPublisher.EffectivePublish(e, live)));
            }
            var plan = SyncPlanner.Plan(m, state, profile);
            UpdateAvailable = plan.RevisionAhead || plan.HasPackageChanges;
            UpdateBadge = plan.RevisionAhead ? $"Ada update r{m.Revision}" : plan.HasPackageChanges ? "Belum lengkap" : "";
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
        if (Manifest == null) await RefreshAsync();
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
            }
            await Dialogs.InfoAsync("Sync", $"Profil {profile.Name} sudah sama dengan manifest r{m.Revision}.");
            return;
        }
        var details = string.Join("\n", plan.Actions.Select(a => "• " + a.Describe()));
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
    }

    [RelayCommand]
    private async Task PlayAsync()
    {
        var profile = CurrentProfile;
        if (profile == null) return;
        if (Manifest != null)
        {
            var plan = Svc.Plan(profile, Manifest);
            if (plan.HasPackageChanges &&
                await Dialogs.ConfirmAsync("Belum sinkron", $"Profil {profile.Name} belum sama dengan manifest r{Manifest.Revision}. Sync dulu?",
                    null, "Sync dulu", "Main saja"))
            {
                await SyncAsync();
                return;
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
