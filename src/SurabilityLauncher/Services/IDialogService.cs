namespace SurabilityLauncher.Services;

/// <summary>UI interactions the view models need from the window.</summary>
public interface IDialogService
{
    /// <param name="cancelIsDefault">Enter and the initial focus go to the cancel button (risky actions).</param>
    Task<bool> ConfirmAsync(string title, string message, string? details, string okText, string cancelText = "Batal", bool danger = false,
        bool cancelIsDefault = false);
    /// <summary>Dialog with several buttons; returns the index of the clicked one, -1 when closed.</summary>
    Task<int> ChoiceAsync(string title, string message, string? details, params string[] buttons);
    Task InfoAsync(string title, string message, string? details = null);
    Task<string?> PromptAsync(string title, string message, string initial = "", bool secret = false);
    Task<IReadOnlyList<string>> PickFilesAsync(string title, bool multiple, params string[] patterns);
    Task<string?> PickFolderAsync(string title);
    Task SetClipboardAsync(string text);
    void OpenUrl(string url);
}
