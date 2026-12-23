using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using SurabilityLauncher.Services;
using SurabilityLauncher.ViewModels;

namespace SurabilityLauncher.Views;

public partial class MainWindow : Window, IDialogService
{
    public MainWindow()
    {
        InitializeComponent();
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Closed += (_, _) => (DataContext as MainViewModel)?.Shutdown();
    }

    private static IReadOnlyList<string> DroppedPaths(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? new List<string>();

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var files = DroppedPaths(e);
        if (files.Count == 0 || DataContext is not MainViewModel vm) return;
        vm.SelectedTab = MainViewModel.TabMods;
        await vm.InstallFilesAsync(files);
    }

    public Task<bool> ConfirmAsync(string title, string message, string? details, string okText, string cancelText = "Batal", bool danger = false,
        bool cancelIsDefault = false) =>
        Dialogs.ConfirmAsync(this, title, message, details, okText, cancelText, danger, cancelIsDefault);

    public Task<int> ChoiceAsync(string title, string message, string? details, params string[] buttons) =>
        Dialogs.ChoiceAsync(this, title, message, details, buttons);

    public Task InfoAsync(string title, string message, string? details = null) =>
        Dialogs.ConfirmAsync(this, title, message, details, "OK", null, false, false);

    public Task<string?> PromptAsync(string title, string message, string initial = "", bool secret = false) =>
        Dialogs.PromptAsync(this, title, message, initial, secret);

    public async Task<IReadOnlyList<string>> PickFilesAsync(string title, bool multiple, params string[] patterns)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = multiple,
            FileTypeFilter = new[] { new FilePickerFileType(string.Join(", ", patterns)) { Patterns = patterns } },
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault();
    }

    public async Task SetClipboardAsync(string text)
    {
        if (Clipboard != null) await Clipboard.SetTextAsync(text);
    }

    public void OpenUrl(string url)
    {
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
}
