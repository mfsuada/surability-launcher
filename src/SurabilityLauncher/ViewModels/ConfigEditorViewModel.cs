using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SurabilityLauncher.Core;
using SurabilityLauncher.Core.Config;

namespace SurabilityLauncher.ViewModels;

public sealed partial class CfgEntryViewModel : ObservableObject
{
    private readonly ConfigEditorViewModel _owner;

    public CfgEntryViewModel(ConfigEditorViewModel owner, CfgEntry entry)
    {
        _owner = owner;
        Entry = entry;
        _value = entry.Value;
    }

    public CfgEntry Entry { get; }
    public string Key => Entry.Key;
    public string? Description => Entry.Description;
    public bool HasDescription => !string.IsNullOrEmpty(Entry.Description);
    public IReadOnlyList<string> Choices => Entry.AcceptableValues;
    public bool HasChoices => Entry.AcceptableValues.Count > 0 && !Entry.IsBoolean;
    public bool IsBool => Entry.IsBoolean;
    public bool IsText => !HasChoices && !IsBool;
    public string Meta
    {
        get
        {
            var parts = new List<string>();
            if (Entry.SettingType != null) parts.Add(Entry.SettingType);
            if (Entry.DefaultValue != null) parts.Add($"default: {Entry.DefaultValue}");
            if (Entry.AcceptableRange != null) parts.Add($"rentang: {Entry.AcceptableRange}");
            return string.Join(" · ", parts);
        }
    }

    [ObservableProperty] private string _value;

    public bool BoolValue
    {
        get => string.Equals(Value, "true", StringComparison.OrdinalIgnoreCase);
        set => Value = value ? "true" : "false";
    }

    partial void OnValueChanged(string value)
    {
        Entry.Value = value;
        OnPropertyChanged(nameof(BoolValue));
        _owner.MarkDirty();
    }
}

public sealed partial class CfgSectionViewModel : ObservableObject
{
    public CfgSectionViewModel(string name, IEnumerable<CfgEntryViewModel> entries)
    {
        Name = string.IsNullOrEmpty(name) ? "(tanpa section)" : name;
        Entries = new ObservableCollection<CfgEntryViewModel>(entries);
    }

    public string Name { get; }
    public ObservableCollection<CfgEntryViewModel> Entries { get; }
}

/// <summary>Config tab: list <c>BepInEx\config\*.cfg</c>, edit values, write back preserving comments.</summary>
public sealed partial class ConfigEditorViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private CfgFile? _file;
    private List<string> _allFiles = new();

    public ConfigEditorViewModel(MainViewModel main) => _main = main;

    public ObservableCollection<string> Files { get; } = new();
    public ObservableCollection<CfgSectionViewModel> Sections { get; } = new();

    [ObservableProperty] private string? _selectedFile;
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private string _info = "Pilih file config di kiri.";

    public void Reload()
    {
        var profile = _main.CurrentProfile;
        _allFiles = profile != null && Directory.Exists(profile.ConfigDir)
            ? Directory.EnumerateFiles(profile.ConfigDir, "*.cfg", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(profile.ConfigDir, f))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();
        ApplyFilter();
        if (SelectedFile != null && !_allFiles.Contains(SelectedFile)) SelectedFile = null;
        if (_allFiles.Count == 0) Info = "Belum ada file config. BepInEx membuatnya saat game pertama kali dijalankan.";
    }

    partial void OnFilterChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        var keep = SelectedFile;
        Files.Clear();
        foreach (var f in _allFiles.Where(f => string.IsNullOrWhiteSpace(Filter) || f.Contains(Filter, StringComparison.OrdinalIgnoreCase)))
            Files.Add(f);
        if (keep != null && Files.Contains(keep)) SelectedFile = keep;
    }

    partial void OnSelectedFileChanged(string? value) => Load();

    public void MarkDirty() => IsDirty = true;

    private void Load()
    {
        Sections.Clear();
        IsDirty = false;
        _file = null;
        var profile = _main.CurrentProfile;
        if (profile == null || SelectedFile == null) return;
        try
        {
            _file = CfgFile.Load(Path.Combine(profile.ConfigDir, SelectedFile));
            foreach (var g in _file.Entries.GroupBy(e => e.Section))
                Sections.Add(new CfgSectionViewModel(g.Key, g.Select(e => new CfgEntryViewModel(this, e))));
            Info = $"{SelectedFile} · {_file.Entries.Count} pengaturan";
            IsDirty = false;
        }
        catch (Exception ex)
        {
            Info = $"Tidak bisa membaca {SelectedFile}: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ReloadFile() => Load();

    [RelayCommand]
    private async Task SaveAsync()
    {
        var profile = _main.CurrentProfile;
        if (profile == null || _file == null || SelectedFile == null) return;
        if (_main.Svc.Platform.IsProcessRunning("valheim") &&
            !await _main.Dialogs.ConfirmAsync("Valheim sedang berjalan",
                "Valheim masih berjalan. BepInEx bisa menimpa perubahan ini, dan kebanyakan config baru terbaca saat game dijalankan ulang. Tetap simpan?",
                null, "Tetap simpan"))
            return;
        try
        {
            var changed = _file.Entries.Count(e => e.IsModified);
            _file.Save(Path.Combine(profile.ConfigDir, SelectedFile));
            IsDirty = false;
            AppLog.Info($"Saved {SelectedFile} ({changed} values) in {profile.Name}");
            _main.SetStatus($"{SelectedFile} disimpan ({changed} nilai berubah).");
        }
        catch (Exception ex)
        {
            await _main.Dialogs.InfoAsync("Gagal menyimpan", ex.Message);
        }
    }
}
