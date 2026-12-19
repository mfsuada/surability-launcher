using SurabilityLauncher.Core.Game;
using SurabilityLauncher.Core.Platform;
using SurabilityLauncher.Core.Profiles;
using Xunit;

namespace SurabilityLauncher.Core.Tests;

public class GameLauncherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sl-gl-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private Profile NewProfile(bool withDoorstop)
    {
        var p = new Profile("P", Path.Combine(_root, "P"));
        p.EnsureCreated();
        File.WriteAllText(p.PreloaderDll, "x");
        if (withDoorstop) File.WriteAllText(Path.Combine(p.Root, "winhttp.dll"), "x");
        return p;
    }

    private sealed class FakePlatform : IPlatform
    {
        public bool Direct { get; init; } = true;
        public bool SteamReady { get; set; } = true;
        public List<(string Exe, IReadOnlyList<string> Args)> Started { get; } = new();
        public List<(string Exe, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string> Env, string Dll)> Direct_ { get; } = new();
        public bool DoorstopLoads { get; init; } = true;

        public string? FindSteamPath() => null;
        public string? FindSteamExe() => null;
        public string SteamExeName => "steam.exe";
        public bool IsProcessRunning(string processName) => processName == "steam" && SteamReady;
        public void StartProcess(string exe, IReadOnlyList<string> args, string? workingDir = null)
        {
            Started.Add((exe, args));
            if (args.Contains("-silent")) SteamReady = true;
        }
        public void OpenPath(string path) { }
        public string DesktopDir => "";
        public void CreateShortcut(string a, string b, string c, string d, string? e, string f) { }
        public ICredentialStore Credentials { get; } = new MemoryCredentialStore();
        public string? RunAndCapture(string exe, string args, TimeSpan timeout) => null;
        public bool SupportsDirectLaunch => Direct;
        public bool IsSteamReady() => SteamReady;
        public DirectLaunchResult StartGameWithDoorstop(string exePath, IReadOnlyList<string> args, string workingDir,
            IReadOnlyDictionary<string, string> env, string doorstopDll)
        {
            Direct_.Add((exePath, args, env, doorstopDll));
            return new DirectLaunchResult(42, DoorstopLoads, DoorstopLoads ? "ok" : "blocked");
        }
    }

    [Fact]
    public async Task Direct_StartsValheimWithDoorstopFromProfile_AndSteamEnv()
    {
        var p = NewProfile(withDoorstop: true);
        var fake = new FakePlatform();
        var problem = await GameLauncher.LaunchModdedAsync(fake, new LauncherSettings(), p, "steam.exe", "/game", null, CancellationToken.None);

        Assert.Null(problem);
        var call = Assert.Single(fake.Direct_);
        Assert.Equal(Path.Combine("/game", "valheim.exe"), call.Exe);
        Assert.Equal(new[] { "--doorstop-enabled", "true", "--doorstop-target-assembly", p.PreloaderDll }, call.Args);
        Assert.Equal("892970", call.Env["SteamAppId"]);
        Assert.Equal(Path.Combine(p.Root, "winhttp.dll"), call.Dll);
        Assert.Empty(fake.Started); // no steam -applaunch
    }

    [Fact]
    public async Task Direct_ReportsProblem_WhenDoorstopDidNotLoad()
    {
        var p = NewProfile(withDoorstop: true);
        var fake = new FakePlatform { DoorstopLoads = false };
        var problem = await GameLauncher.LaunchModdedAsync(fake, new LauncherSettings(), p, "steam.exe", "/game", null, CancellationToken.None);
        Assert.Contains("tanpa mod", problem);
    }

    [Fact]
    public async Task Direct_StartsSteamSilently_WhenNotRunning()
    {
        var p = NewProfile(withDoorstop: true);
        var fake = new FakePlatform { SteamReady = false };
        var problem = await GameLauncher.LaunchModdedAsync(fake, new LauncherSettings(), p, "steam.exe", "/game", null, CancellationToken.None);
        Assert.Null(problem);
        Assert.Contains(fake.Started, s => s.Exe == "steam.exe" && s.Args.SequenceEqual(new[] { "-silent" }));
        Assert.Single(fake.Direct_);
    }

    [Fact]
    public async Task SteamMode_UsesApplaunchWithDoorstopArgs()
    {
        var p = NewProfile(withDoorstop: true);
        var fake = new FakePlatform();
        var problem = await GameLauncher.LaunchModdedAsync(fake, new LauncherSettings { LaunchMode = "steam" }, p, "steam.exe",
            Path.Combine(_root, "game-missing"), null, CancellationToken.None);
        Assert.Null(problem);
        Assert.Empty(fake.Direct_);
        var s = Assert.Single(fake.Started);
        Assert.Equal(new[] { "-applaunch", "892970", "--doorstop-enabled", "true", "--doorstop-target-assembly", p.PreloaderDll }, s.Args);
    }

    [Fact]
    public void UseDirect_FalseWithoutProfileDoorstopOrOnUnsupportedPlatform()
    {
        Assert.False(GameLauncher.UseDirect(new FakePlatform(), new LauncherSettings(), NewProfile(withDoorstop: false)));
        Assert.False(GameLauncher.UseDirect(new FakePlatform { Direct = false }, new LauncherSettings(), NewProfile(withDoorstop: true)));
        Assert.True(GameLauncher.UseDirect(new FakePlatform(), new LauncherSettings(), NewProfile(withDoorstop: true)));
    }

    [Fact]
    public void VanillaArgs_DisableDoorstop() =>
        Assert.Equal(new[] { "-applaunch", "892970", "--doorstop-enabled", "false" }, GameLauncher.VanillaArgs());
}
