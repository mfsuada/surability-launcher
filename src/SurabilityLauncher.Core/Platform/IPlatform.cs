namespace SurabilityLauncher.Core.Platform;

/// <summary>OS-specific services. Windows is the only real implementation today; Core stays platform-agnostic.</summary>
public interface IPlatform
{
    /// <summary>Steam install folder (Windows: <c>HKCU\Software\Valve\Steam\SteamPath</c>).</summary>
    string? FindSteamPath();

    /// <summary>Steam executable (Windows: <c>HKCU\Software\Valve\Steam\SteamExe</c>).</summary>
    string? FindSteamExe();

    string SteamExeName { get; }
    bool IsProcessRunning(string processName);
    void StartProcess(string exe, IReadOnlyList<string> args, string? workingDir = null);
    void OpenPath(string path);
    string DesktopDir { get; }
    void CreateShortcut(string shortcutPath, string target, string arguments, string workingDir, string? iconPath, string description);
    ICredentialStore Credentials { get; }

    /// <summary>True when the game can be started directly with Doorstop loaded from the profile.</summary>
    bool SupportsDirectLaunch { get; }

    /// <summary>Steam is running and a user is logged in (needed for a direct game start).</summary>
    bool IsSteamReady();

    /// <summary>Starts the game process with Unity Doorstop loaded from <paramref name="doorstopDll"/>.</summary>
    DirectLaunchResult StartGameWithDoorstop(string exePath, IReadOnlyList<string> args, string workingDir,
        IReadOnlyDictionary<string, string> env, string doorstopDll);

    /// <summary>Runs a command and returns trimmed stdout, or null if it failed.</summary>
    string? RunAndCapture(string exe, string args, TimeSpan timeout);
}

public sealed record DirectLaunchResult(int ProcessId, bool DoorstopLoaded, string Detail);

public interface ICredentialStore
{
    string? Read(string target);
    void Write(string target, string userName, string secret);
    void Delete(string target);
}

public static class PlatformFactory
{
    public static IPlatform Create() =>
        OperatingSystem.IsWindows() ? new WindowsPlatform() : new GenericPlatform();
}
