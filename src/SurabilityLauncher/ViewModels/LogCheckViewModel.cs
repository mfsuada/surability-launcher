using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SurabilityLauncher.Core.Logs;

namespace SurabilityLauncher.ViewModels;

public sealed class ErrorGroupViewModel
{
    public ErrorGroupViewModel(ErrorGroup g)
    {
        Header = $"[{g.Level}] {g.Source}  ×{g.Count}";
        Samples = string.Join("\n\n", g.Samples) + (g.Count > g.Samples.Count ? $"\n\n… dan {g.Count - g.Samples.Count} lagi" : "");
    }

    public string Header { get; }
    public string Samples { get; }
}

/// <summary>Cek log tab: summary of the profile's last BepInEx run.</summary>
public sealed partial class LogCheckViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public LogCheckViewModel(MainViewModel main) => _main = main;

    public ObservableCollection<string> Loaded { get; } = new();
    public ObservableCollection<string> Issues { get; } = new();
    public ObservableCollection<string> NotLoaded { get; } = new();
    public ObservableCollection<ErrorGroupViewModel> ErrorGroups { get; } = new();

    [ObservableProperty] private string _header = "Belum dibaca.";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _loadedTitle = "Plugin dimuat";
    [ObservableProperty] private string _issuesTitle = "Masalah saat memuat";
    [ObservableProperty] private string _notLoadedTitle = "Aktif tapi tidak dimuat";
    [ObservableProperty] private string _errorsTitle = "Error / Fatal";
    [ObservableProperty] private bool _hasLog;

    [RelayCommand]
    public void Refresh()
    {
        Loaded.Clear();
        Issues.Clear();
        NotLoaded.Clear();
        ErrorGroups.Clear();
        var profile = _main.CurrentProfile;
        var result = profile == null ? null : _main.Svc.CheckLog(profile);
        HasLog = result != null;
        if (result == null)
        {
            Header = "LogOutput.log belum ada di profil ini. Main sekali, lalu buka tab ini lagi.";
            Summary = "";
            return;
        }
        var r = result.Report;
        Header = $"BepInEx {r.BepInExVersion} · BepInExPack {r.PackVersion} · Valheim {r.ValheimVersion} · sesi {r.Date} (file {result.LogTime:d MMM HH:mm})";
        foreach (var l in r.Loaded) Loaded.Add($"{l.Name} {l.Version}");
        foreach (var i in r.Issues) Issues.Add($"{i.Kind}: {i.Message}");
        foreach (var n in result.EnabledButNotLoaded) NotLoaded.Add(n);
        foreach (var g in r.ErrorGroups) ErrorGroups.Add(new ErrorGroupViewModel(g));
        LoadedTitle = $"Plugin dimuat ({r.Loaded.Count}{(r.PluginsToLoad is { } n2 ? $" dari {n2}" : "")})";
        IssuesTitle = $"Masalah saat memuat ({r.Issues.Count})";
        NotLoadedTitle = $"Aktif tapi tidak dimuat ({result.EnabledButNotLoaded.Count})";
        ErrorsTitle = $"Error / Fatal ({r.TotalErrors} baris dari {r.ErrorGroups.Count} sumber)";
        var ok = r.Issues.Count == 0 && result.EnabledButNotLoaded.Count == 0;
        Summary = ok
            ? $"✔ Semua {r.Loaded.Count} plugin termuat tanpa masalah load."
            : $"⚠ {r.Issues.Count} masalah load, {result.EnabledButNotLoaded.Count} mod aktif tidak termuat.";
    }
}
