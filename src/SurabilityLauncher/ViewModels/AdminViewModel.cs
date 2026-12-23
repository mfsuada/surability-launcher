using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SurabilityLauncher.Core;
using SurabilityLauncher.Core.Admin;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Services;

namespace SurabilityLauncher.ViewModels;

public sealed partial class ConfigPublishItemViewModel : ObservableObject
{
    private readonly AdminViewModel _owner;
    private readonly bool _ready;

    public ConfigPublishItemViewModel(AdminViewModel owner, string file, bool publish, string mode, bool inLive)
    {
        _owner = owner;
        File = file;
        _publish = publish;
        _mode = mode;
        InLive = inLive;
        _ready = true;
    }

    public string File { get; }
    public bool InLive { get; }
    public string LiveText => InLive ? "ada di manifest" : "";
    public static IReadOnlyList<string> Modes { get; } = new[] { "force", "default" };

    [ObservableProperty] private bool _publish;
    [ObservableProperty] private string _mode;

    partial void OnPublishChanged(bool value) { if (_ready) _owner.SaveConfigFlag(this); }
    partial void OnModeChanged(string value) { if (_ready) _owner.SaveConfigFlag(this); }
}

/// <summary>Admin tab: config publish flags and the Publish flow (diff → explicit confirmation → GitHub).</summary>
public sealed partial class AdminViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public AdminViewModel(MainViewModel main) => _main = main;

    public ObservableCollection<ConfigPublishItemViewModel> Configs { get; } = new();

    [ObservableProperty] private string _configFilter = "";
    [ObservableProperty] private string _lastResult = "";
    [ObservableProperty] private string _profileInfo = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPending), nameof(PendingTitle), nameof(PendingLines))]
    private IReadOnlyList<PendingChange> _pending = Array.Empty<PendingChange>();

    public bool HasPending => Pending.Count > 0;
    public string PendingTitle => $"Ada {Pending.Count} perubahan siap publish";
    public string PendingLines => string.Join("\n", Pending.Select(p => $"~ {p.Id}: {p.Describe()}"));

    partial void OnConfigFilterChanged(string value) => Reload();

    public void Reload()
    {
        Configs.Clear();
        var profile = _main.CurrentProfile;
        if (profile == null)
        {
            Pending = Array.Empty<PendingChange>();
            return;
        }
        var live = _main.Manifest ?? new SyncManifest();
        var state = profile.LoadState();
        Pending = _main.Manifest == null ? Array.Empty<PendingChange>() : ManifestPublisher.PendingVersionChanges(state, live);
        ProfileInfo = $"Profil admin: {profile.Name} · manifest live r{live.Revision}. Publish/Pribadi per mod diatur di tab Mod.";
        foreach (var file in ManifestPublisher.ProfileConfigFiles(profile))
        {
            if (!string.IsNullOrWhiteSpace(ConfigFilter) && !file.Contains(ConfigFilter, StringComparison.OrdinalIgnoreCase)) continue;
            state.Configs.TryGetValue(file, out var cs);
            var inLive = live.Configs.Any(c => string.Equals(c.File, file, StringComparison.OrdinalIgnoreCase));
            Configs.Add(new ConfigPublishItemViewModel(this, file, ManifestPublisher.EffectiveConfigPublish(file, cs, live),
                ManifestPublisher.ConfigMode(file, cs, live), inLive));
        }
        // Published configs first.
        var sorted = Configs.OrderByDescending(c => c.Publish).ThenBy(c => c.File, StringComparer.OrdinalIgnoreCase).ToList();
        Configs.Clear();
        foreach (var c in sorted) Configs.Add(c);
    }

    public void SaveConfigFlag(ConfigPublishItemViewModel item)
    {
        var profile = _main.CurrentProfile;
        if (profile == null) return;
        _main.Svc.SetConfigPublish(profile, item.File, item.Publish, item.Mode);
        _main.SetStatus($"Config {item.File}: {(item.Publish ? "Publish" : "Pribadi")} ({item.Mode})");
    }

    [RelayCommand]
    private async Task PreparePublishAsync()
    {
        var profile = _main.CurrentProfile;
        if (profile == null) return;
        if (!_main.Svc.Settings.AdminMode)
        {
            await _main.Dialogs.InfoAsync("Publish", "Aktifkan Mode admin dulu di Pengaturan.");
            return;
        }
        PublishPlan? plan = null;
        await _main.RunBusyAsync("Menyiapkan publish…", async () =>
        {
            var fetched = await _main.Svc.FetchManifestAsync(CancellationToken.None);
            if (fetched.Manifest == null || fetched.FromCache)
                throw new InvalidOperationException("Manifest live tidak bisa diambil, publish dibatalkan.");
            _main.Manifest = fetched.Manifest;
            plan = await _main.Admin.PreparePublishAsync(profile, fetched.Manifest, _ => null, CancellationToken.None);
            _main.SetStatus("Siap.");
        });
        if (plan == null) return;

        var dry = AdminPublishService.DryRun ? " [DRY-RUN: tidak ada yang dikirim ke GitHub]" : "";
        var title = (plan.Diff.IsEmpty ? "Publish (tanpa perubahan isi)" : $"Publish manifest r{plan.Candidate.Manifest.Revision}") + dry;
        var warnings = ManifestPublisher.ConfirmationWarnings(plan);
        var confirmed = await _main.Dialogs.ConfirmAsync(title,
            warnings[0] + "\n\nPeriksa baik-baik. Setelah klik \"Ya, publish\", semua teman akan mendapat perubahan ini saat Sync berikutnya.",
            plan.Describe(), "Ya, publish");
        // Empty diff: a second, louder question whose default (Enter/focus) is Batal.
        if (confirmed && warnings.Contains(ManifestPublisher.EmptyDiffWarning))
            confirmed = await _main.Dialogs.ConfirmAsync("Revisi kosong" + dry, ManifestPublisher.EmptyDiffWarning,
                $"Manifest r{plan.Candidate.Manifest.Revision} akan sama isinya dengan r{plan.Candidate.Manifest.Revision - 1}. " +
                "Biasanya ini tanda mod di profil admin belum di-update (klik Cek update → Update semua dulu).",
                "Tetap publish", danger: true, cancelIsDefault: true);
        if (!confirmed)
        {
            LastResult = "Publish dibatalkan.";
            return;
        }
        await _main.RunBusyAsync("Publish…", async () =>
        {
            var progress = new Progress<string>(s => _main.SetStatus(s));
            var result = await _main.Admin.PublishAsync(plan, progress, CancellationToken.None);
            if (result.DryRun)
            {
                LastResult = $"DRY-RUN r{result.Revision}: tidak ada yang dikirim ke GitHub (lihat launcher.log).";
                _main.SetStatus(LastResult);
                await _main.Dialogs.InfoAsync("Dry-run publish", LastResult);
                return;
            }
            LastResult = $"Terpublish r{result.Revision}: commit {result.CommitSha[..Math.Min(7, result.CommitSha.Length)]}, release {result.ReleaseUrl}";
            _main.SetStatus(LastResult);
            await _main.Dialogs.InfoAsync("Publish berhasil",
                $"Manifest r{result.Revision} sudah live.",
                $"Commit: {result.CommitSha}\nRelease: {result.ReleaseUrl}\n\nBatal/rollback: revisi sebelumnya tetap ada sebagai release manifest-r{result.Revision - 1}; " +
                $"commit bisa di-revert di GitHub ({AppInfo.RepoUrl}/commits/{AppInfo.RepoBranch}).");
            await _main.RefreshCommand.ExecuteAsync(null);
        });
    }
}
