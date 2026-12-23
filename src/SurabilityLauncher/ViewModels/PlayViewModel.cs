using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SurabilityLauncher.Core;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Services;

namespace SurabilityLauncher.ViewModels;

/// <summary>
/// "Main Surability" shortcut (<c>--play</c>): check the manifest, sync what's missing (never removes anything), launch, close.
/// </summary>
public sealed partial class PlayViewModel : ObservableObject
{
    private readonly LauncherService _svc;
    private readonly string _profileName;
    private readonly bool _launch;

    public PlayViewModel(LauncherService svc, string profileName, bool launch)
    {
        _svc = svc;
        _profileName = profileName;
        _launch = launch;
        Title = $"Main {profileName}";
        _ = RunAsync();
    }

    public string Title { get; }
    [ObservableProperty] private string _status = "Memeriksa manifest…";
    [ObservableProperty] private string _detail = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _indeterminate = true;
    [ObservableProperty] private bool _failed;
    [ObservableProperty] private bool _done;

    private async Task RunAsync()
    {
        try
        {
            if (_svc.Platform.IsProcessRunning("valheim"))
            {
                Fail("Valheim sudah berjalan.");
                return;
            }
            var profile = _svc.GetOrCreateProfile(_profileName);
            var fetched = await _svc.FetchManifestAsync(CancellationToken.None);
            if (fetched.Manifest != null)
            {
                var m = fetched.Manifest;
                Detail = fetched.FromCache ? $"Offline, pakai manifest r{m.Revision} dari cache." : $"Manifest r{m.Revision}: {m.Notes}";
                var plan = _svc.Plan(profile, m);
                // Config-only differences (BepInEx rewrites cfgs on every run) don't trigger a Sync from the shortcut;
                // forced configs are re-applied on a new revision or an explicit Sync.
                // Admin: unpublished local updates (ahead of the manifest) are never silently downgraded here.
                var admin = _svc.Settings.AdminMode;
                if (plan.NeedsSync(admin))
                {
                    if (admin) plan = plan.WithoutAheadOfManifest();
                    Status = $"Sync {plan.Actions.Count} perubahan…";
                    var progress = new Progress<SyncProgress>(p =>
                    {
                        Status = $"[{p.Step}/{p.Total}] {p.Message}";
                        Indeterminate = p.Fraction == null;
                        if (p.Fraction != null) Progress = p.Fraction.Value;
                    });
                    var result = await Task.Run(() => _svc.SyncAsync(profile, m, plan, progress, CancellationToken.None));
                    if (!result.Success)
                    {
                        Fail("Sync gagal: " + string.Join("; ", result.Failed));
                        return;
                    }
                }
            }
            else if (!profile.HasBepInEx)
            {
                Fail($"Tidak bisa mengambil manifest ({fetched.Error}) dan profil belum pernah di-Sync.");
                return;
            }

            if (!_launch)
            {
                Status = "Siap (tanpa menjalankan game).";
                Done = true;
                return;
            }
            Status = "Menjalankan Valheim lewat Steam…";
            Indeterminate = true;
            var launchProgress = new Progress<string>(s => Status = s);
            var problem = await Task.Run(() => _svc.PlayModdedAsync(profile, launchProgress, CancellationToken.None));
            if (problem != null)
            {
                Fail(problem);
                return;
            }
            Status = "Valheim dijalankan. Jendela ini menutup sendiri.";
            Done = true;
            await Task.Delay(TimeSpan.FromSeconds(6));
            Close();
        }
        catch (Exception ex)
        {
            AppLog.Error("--play failed", ex);
            Fail(ex.Message);
        }
    }

    private void Fail(string message)
    {
        Status = message;
        Failed = true;
        Indeterminate = false;
        AppLog.Warn($"--play: {message}");
    }

    [RelayCommand]
    private void Close()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d) d.Shutdown();
    }

    [RelayCommand]
    private void OpenLauncher()
    {
        var exe = Environment.ProcessPath;
        if (exe != null) _svc.Platform.StartProcess(exe, Array.Empty<string>());
        Close();
    }
}
