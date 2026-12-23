using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SurabilityLauncher.Core;
using SurabilityLauncher.Core.Admin;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Profiles;

namespace SurabilityLauncher.ViewModels;

/// <summary>A row in the Mod tab: an installed item and/or a manifest item.</summary>
public sealed partial class ModItemViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private bool _suppress;

    public ModItemViewModel(MainViewModel owner, string id, ModEntry? entry, string? manifestVersion, bool inManifest, bool showPublish, bool publish)
    {
        _owner = owner;
        Id = id;
        Entry = entry;
        ManifestVersion = manifestVersion;
        InManifest = inManifest;
        ShowPublish = showPublish && entry != null && entry.Kind != ModKind.BepInEx;
        _suppress = true;
        IsEnabled = entry?.Enabled ?? false;
        Publish = publish;
        _suppress = false;
    }

    public string Id { get; }
    public ModEntry? Entry { get; }
    public string? ManifestVersion { get; }
    public bool InManifest { get; }
    public bool ShowPublish { get; }
    /// <summary>Admin: installed version differs from the live manifest and goes out with the next publish.</summary>
    public PendingChange? PendingPublish { get; init; }
    public bool HasPendingPublish => PendingPublish != null;
    public string PendingPublishText => PendingPublish?.Describe() ?? "";

    public string Name => Entry?.Kind == ModKind.BepInEx ? "BepInExPack" : Entry?.Name is { Length: > 0 } n && Entry.Kind == ModKind.Package ? n : Id;

    public string Subtitle
    {
        get
        {
            var author = Entry?.Author ?? (Id.Contains('-') ? Id.Split('-')[0] : null);
            var source = Entry?.Source switch
            {
                ModSource.Manifest => "dari manifest",
                ModSource.Thunderstore => "Thunderstore",
                ModSource.Local => "file lokal",
                _ => "belum terpasang",
            };
            return author != null ? $"{author} · {source}" : source;
        }
    }

    public string VersionText => Entry?.Version ?? ManifestVersion ?? "";

    public bool CanToggle => Entry != null && Entry.Kind != ModKind.BepInEx;
    public bool CanRemove => Entry != null && !InManifest && Entry.Kind != ModKind.BepInEx;
    public bool CanEditPublish => ShowPublish && !AppInfo.IsAlwaysPrivate(Id);
    public string PublishTip => AppInfo.IsAlwaysPrivate(Id)
        ? "Plugin ini selalu pribadi (khusus admin), tidak pernah ikut manifest."
        : "Publish = ikut manifest untuk teman-teman. Pribadi = hanya di profil ini.";

    public string? Badge
    {
        get
        {
            if (Entry == null) return "belum terpasang";
            if (PendingPublish != null) return "belum dipublish";
            if (InManifest && ManifestVersion != null && SemVer.Compare(Entry.Version, ManifestVersion) != 0) return $"manifest {ManifestVersion}";
            if (!Entry.Enabled) return "nonaktif";
            if (!InManifest) return "di luar manifest";
            return null;
        }
    }

    public bool HasBadge => Badge != null;

    public IBrush BadgeBrush => Badge switch
    {
        "belum terpasang" => Brush.Parse("#B54708"),
        "nonaktif" => Brush.Parse("#475467"),
        "di luar manifest" => Brush.Parse("#6941C6"),
        "belum dipublish" => Brush.Parse("#0E7090"),
        _ => Brush.Parse("#C4320A"),
    };

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private bool _publish;

    partial void OnIsEnabledChanged(bool value)
    {
        if (_suppress || Entry == null) return;
        _owner.ToggleMod(this, value);
    }

    partial void OnPublishChanged(bool value)
    {
        if (_suppress || Entry == null) return;
        _owner.SetPublish(this, value);
    }

    /// <summary>Puts the switch back without triggering another action (after a failed toggle).</summary>
    public void Revert(bool enabled)
    {
        _suppress = true;
        IsEnabled = enabled;
        _suppress = false;
    }

    [RelayCommand]
    private Task Remove() => _owner.RemoveModAsync(this);
}
