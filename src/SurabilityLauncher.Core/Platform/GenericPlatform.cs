using System.Diagnostics;

namespace SurabilityLauncher.Core.Platform;

/// <summary>Fallback for non-Windows hosts (tests, a future macOS port). No registry, no credential vault.</summary>
public sealed class GenericPlatform : IPlatform
{
    public string? FindSteamPath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var candidate in new[]
                 {
                     Path.Combine(home, ".steam", "steam"),
                     Path.Combine(home, ".local", "share", "Steam"),
                     Path.Combine(home, "Library", "Application Support", "Steam"),
                 })
            if (Directory.Exists(candidate)) return candidate;
        return null;
    }

    public string? FindSteamExe() => null;
    public string SteamExeName => "steam";

    public bool IsProcessRunning(string processName) => Process.GetProcessesByName(processName).Length > 0;

    public void StartProcess(string exe, IReadOnlyList<string> args, string? workingDir = null)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = workingDir ?? "" };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process.Start(psi);
    }

    public void OpenPath(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    public string DesktopDir => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    public void CreateShortcut(string shortcutPath, string target, string arguments, string workingDir, string? iconPath, string description) =>
        throw new PlatformNotSupportedException("Shortcut hanya didukung di Windows.");

    public ICredentialStore Credentials { get; } = new MemoryCredentialStore();

    public bool SupportsDirectLaunch => false;
    public bool IsSteamReady() => IsProcessRunning("steam");

    public DirectLaunchResult StartGameWithDoorstop(string exePath, IReadOnlyList<string> args, string workingDir,
        IReadOnlyDictionary<string, string> env, string doorstopDll) =>
        throw new PlatformNotSupportedException("Launch langsung hanya didukung di Windows.");

    public string? RunAndCapture(string exe, string args, TimeSpan timeout) => ProcessUtil.RunAndCapture(exe, args, timeout);
}

public sealed class MemoryCredentialStore : ICredentialStore
{
    private readonly Dictionary<string, string> _store = new();
    public string? Read(string target) => _store.TryGetValue(target, out var v) ? v : null;
    public void Write(string target, string userName, string secret) => _store[target] = secret;
    public void Delete(string target) => _store.Remove(target);
}

internal static class ProcessUtil
{
    public static string? RunAndCapture(string exe, string args, TimeSpan timeout)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = false,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try { p.Kill(true); } catch (InvalidOperationException) { }
                return null;
            }
            return p.ExitCode == 0 ? output.Result.Trim() : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
        catch (InvalidOperationException) { return null; }
    }
}
