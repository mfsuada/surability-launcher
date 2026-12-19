using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SurabilityLauncher.Core;
using SurabilityLauncher.Core.Game;

namespace SurabilityLauncher.ViewModels;

/// <summary>Pengaturan tab: game/Steam paths, manifest URL and admin mode (token in Windows Credential Manager).</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private bool _suppress;

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        var s = main.Svc.Settings;
        var (steam, game) = main.Svc.DetectGame();
        _gameDir = s.GameDir ?? game ?? "";
        _steamExe = s.SteamExe ?? steam ?? "";
        _manifestUrl = s.ManifestUrl;
        _adminMode = s.AdminMode;
        UpdateTokenStatus();
    }

    [ObservableProperty] private string _gameDir;
    [ObservableProperty] private string _steamExe;
    [ObservableProperty] private string _manifestUrl;
    [ObservableProperty] private bool _adminMode;
    [ObservableProperty] private string _tokenStatus = "";
    [ObservableProperty] private string _detectInfo = "";

    public bool GhAvailable => _main.Svc.Platform.RunAndCapture("gh", "--version", TimeSpan.FromSeconds(5)) != null;

    private void UpdateTokenStatus()
    {
        var has = _main.Admin.ReadToken() != null;
        TokenStatus = has
            ? $"Token tersimpan di Windows Credential Manager ({AppInfo.CredentialTarget})."
            : "Belum ada token.";
    }

    [RelayCommand]
    private void Detect()
    {
        var platform = _main.Svc.Platform;
        var steam = platform.FindSteamExe();
        var game = GameLocator.FindGameDir(platform.FindSteamPath());
        if (steam != null) SteamExe = steam;
        if (game != null) GameDir = game;
        DetectInfo = $"Steam: {steam ?? "tidak ketemu"} · Valheim: {game ?? "tidak ketemu"}";
    }

    [RelayCommand]
    private async Task BrowseGameDirAsync()
    {
        var dir = await _main.Dialogs.PickFolderAsync("Pilih folder Valheim (berisi valheim.exe)");
        if (dir != null) GameDir = dir;
    }

    [RelayCommand]
    private async Task BrowseSteamAsync()
    {
        var files = await _main.Dialogs.PickFilesAsync("Pilih steam.exe", false, "steam.exe", "*.exe");
        if (files.Count > 0) SteamExe = files[0];
    }

    [RelayCommand]
    private void ResetManifestUrl() => ManifestUrl = AppInfo.DefaultManifestUrl;

    [RelayCommand]
    private async Task SaveAsync()
    {
        var s = _main.Svc.Settings;
        if (!string.IsNullOrWhiteSpace(GameDir) && !File.Exists(Path.Combine(GameDir, "valheim.exe")))
        {
            await _main.Dialogs.InfoAsync("Pengaturan", "Folder game itu tidak berisi valheim.exe.");
            return;
        }
        s.GameDir = string.IsNullOrWhiteSpace(GameDir) ? null : GameDir.Trim();
        s.SteamExe = string.IsNullOrWhiteSpace(SteamExe) ? null : SteamExe.Trim();
        s.ManifestUrl = string.IsNullOrWhiteSpace(ManifestUrl) ? AppInfo.DefaultManifestUrl : ManifestUrl.Trim();
        _main.Svc.SaveSettings();
        _main.SetStatus("Pengaturan disimpan.");
        await _main.RefreshCommand.ExecuteAsync(null);
    }

    partial void OnAdminModeChanged(bool value)
    {
        if (_suppress) return;
        _ = ApplyAdminModeAsync(value);
    }

    private async Task ApplyAdminModeAsync(bool enable)
    {
        if (enable && _main.Admin.ReadToken() == null)
        {
            var ok = await AskTokenAsync();
            if (!ok)
            {
                _suppress = true;
                AdminMode = false;
                _suppress = false;
                return;
            }
        }
        _main.Svc.Settings.AdminMode = enable;
        _main.Svc.SaveSettings();
        _main.IsAdmin = enable;
        _main.RebuildModList();
        _main.SetStatus(enable ? "Mode admin aktif." : "Mode admin mati.");
    }

    private async Task<bool> AskTokenAsync()
    {
        var token = await _main.Dialogs.PromptAsync("Mode admin",
            "Tempel GitHub fine-grained token (Contents: read/write untuk mfsuada/surability-launcher). Token hanya disimpan di Windows Credential Manager, tidak di file mana pun.",
            "", secret: true);
        if (string.IsNullOrWhiteSpace(token)) return false;
        return await StoreTokenAsync(token.Trim());
    }

    private async Task<bool> StoreTokenAsync(string token)
    {
        try
        {
            var login = await _main.Admin.CheckLoginAsync(token, CancellationToken.None);
            _main.Admin.SaveToken(token);
            UpdateTokenStatus();
            TokenStatus += $" Login GitHub: {login}.";
            return true;
        }
        catch (Exception ex)
        {
            await _main.Dialogs.InfoAsync("Token ditolak", $"Token tidak bisa dipakai: {ex.Message}");
            return false;
        }
    }

    [RelayCommand]
    private async Task ChangeTokenAsync() => await AskTokenAsync();

    [RelayCommand]
    private async Task UseGhTokenAsync()
    {
        var token = _main.Admin.TokenFromGh();
        if (string.IsNullOrWhiteSpace(token))
        {
            await _main.Dialogs.InfoAsync("gh", "gh.exe tidak ditemukan atau belum login (jalankan: gh auth login).");
            return;
        }
        if (await StoreTokenAsync(token) && !AdminMode) AdminMode = true;
    }

    [RelayCommand]
    private async Task DeleteTokenAsync()
    {
        if (!await _main.Dialogs.ConfirmAsync("Hapus token", "Hapus token GitHub dari Windows Credential Manager dan matikan mode admin?", null, "Hapus", danger: true))
            return;
        _main.Admin.DeleteToken();
        UpdateTokenStatus();
        AdminMode = false;
    }
}
