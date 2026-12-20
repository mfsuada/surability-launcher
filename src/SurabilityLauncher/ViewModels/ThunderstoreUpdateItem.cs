using CommunityToolkit.Mvvm.Input;
using SurabilityLauncher.Core.Updates;

namespace SurabilityLauncher.ViewModels;

/// <summary>A row in the "Thunderstore" update list.</summary>
public sealed partial class ThunderstoreUpdateItem
{
    private readonly MainViewModel _owner;

    public ThunderstoreUpdateItem(MainViewModel owner, ThunderstoreUpdate update, bool admin)
    {
        _owner = owner;
        Id = update.Id;
        Current = update.CurrentVersion;
        Latest = update.LatestVersion;
        CanUpdate = update.CanUpdate;
        PackageUrl = update.PackageUrl;
        Title = $"{update.Id} {update.CurrentVersion} → {update.LatestVersion}";
        Note = update.InManifest
            ? admin
                ? "Di manifest (versi server). Update server dulu, lalu publish manifest baru."
                : "Versi baru ada di Thunderstore, menunggu admin update server."
            : "Di luar manifest: boleh di-update manual.";
        Description = update.Description;
    }

    public string Id { get; }
    public string Current { get; }
    public string Latest { get; }
    public bool CanUpdate { get; }
    public string PackageUrl { get; }
    public string Title { get; }
    public string Note { get; }
    public string? Description { get; }
    public bool HasDescription => !string.IsNullOrEmpty(Description);

    [RelayCommand]
    private Task UpdateAsync() => _owner.UpdateThunderstoreModAsync(this);

    [RelayCommand]
    private void OpenPage() => _owner.Dialogs.OpenUrl(PackageUrl);
}
