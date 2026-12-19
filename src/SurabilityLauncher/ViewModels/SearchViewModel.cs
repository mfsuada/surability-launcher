using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Thunderstore;

namespace SurabilityLauncher.ViewModels;

public sealed partial class SearchResultViewModel : ObservableObject
{
    private readonly SearchViewModel _owner;

    public SearchResultViewModel(SearchViewModel owner, TsIndexPackage p, bool installed)
    {
        _owner = owner;
        Package = p;
        Installed = installed;
    }

    public TsIndexPackage Package { get; }
    public bool Installed { get; }
    public string Title => $"{Package.Name.Replace('_', ' ')}";
    public string Subtitle => $"{Package.Owner} · {Package.LatestVersion?.VersionNumber} · {Package.TotalDownloads:N0} unduhan";
    public string Description => Package.LatestVersion?.Description ?? "";
    public string InstallText => Installed ? "Terpasang" : "Pasang";

    [RelayCommand]
    private Task Install() => _owner.InstallAsync(this);
}

/// <summary>Cari mod tab: search the Thunderstore Valheim index and install with dependencies.</summary>
public sealed partial class SearchViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private IReadOnlyList<TsIndexPackage>? _index;

    public SearchViewModel(MainViewModel main) => _main = main;

    public ObservableCollection<SearchResultViewModel> Results { get; } = new();

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string _info = "Cari mod Thunderstore (Valheim). Indeks diunduh sekali sehari (±25 detik).";

    [RelayCommand]
    private async Task SearchAsync()
    {
        await _main.RunBusyAsync("Memuat indeks Thunderstore…", async () =>
        {
            _index ??= await Task.Run(() => _main.Svc.Thunderstore.GetIndexAsync(false, CancellationToken.None));
            var q = Query.Trim();
            var installed = _main.CurrentProfile?.LoadState() ?? new ModsState();
            var hits = _index
                .Where(p => !p.IsDeprecated)
                .Where(p => q.Length == 0 || p.FullName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            (p.LatestVersion?.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
                .OrderByDescending(p => p.TotalDownloads)
                .Take(60)
                .ToList();
            Results.Clear();
            foreach (var h in hits) Results.Add(new SearchResultViewModel(this, h, installed.Find($"{h.Owner}-{h.Name}") != null));
            Info = $"{hits.Count} hasil dari {_index.Count} paket.";
            _main.SetStatus("Siap.");
        });
    }

    public async Task InstallAsync(SearchResultViewModel item)
    {
        var profile = _main.CurrentProfile;
        var ver = item.Package.LatestVersion?.VersionNumber;
        if (profile == null || ver == null || item.Installed) return;
        if (!await _main.Dialogs.ConfirmAsync("Pasang mod",
                $"Pasang {item.Package.FullName} {ver} (plus dependensinya) ke profil {profile.Name}? Mod ini di luar manifest: pastikan server mengizinkannya.",
                null, "Pasang"))
            return;
        await _main.RunBusyAsync($"Pasang {item.Package.FullName}…", async () =>
        {
            var pkg = new PackageRef(item.Package.Owner, item.Package.Name, ver);
            var progress = new Progress<(long, long?)>(p => _main.SetStatus($"Unduh {pkg.FullName} {Core.Manifest.SyncExecutor.FormatBytes(p.Item1)}",
                p.Item2 is > 0 ? (double)p.Item1 / p.Item2.Value : null));
            await Task.Run(() => _main.Svc.InstallFromThunderstoreAsync(profile, pkg, progress, CancellationToken.None));
            _main.RebuildModList();
            _main.SetStatus($"{pkg.FullName} terpasang.");
        });
    }
}
