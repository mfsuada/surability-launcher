using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Tests.Support;
using SurabilityLauncher.Core.Thunderstore;
using SurabilityLauncher.Core.Util;
using System.Text;
using Xunit;

namespace SurabilityLauncher.Core.Tests;

public class SyncExecutorTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private sealed class FakeTs : IThunderstoreClient
    {
        public Dictionary<string, byte[]> Zips { get; } = new(StringComparer.OrdinalIgnoreCase); // key: Author-Name-ver
        public Dictionary<string, string> Latest { get; } = new(StringComparer.OrdinalIgnoreCase); // key: Author-Name
        public List<string> Requested { get; } = new();
        public string Dir { get; init; } = "";

        public Task<string> GetPackageZipAsync(PackageRef pkg, IProgress<(long Received, long? Total)>? progress, CancellationToken ct)
        {
            Requested.Add(pkg.FullName);
            if (!Zips.TryGetValue(pkg.FullName, out var bytes)) throw new HttpRequestException($"no zip for {pkg.FullName}");
            var path = Path.Combine(Dir, pkg.FullName + ".zip");
            Directory.CreateDirectory(Dir);
            File.WriteAllBytes(path, bytes);
            return Task.FromResult(path);
        }

        public Task<string?> GetLatestVersionAsync(string author, string name, CancellationToken ct) =>
            Task.FromResult(Latest.TryGetValue($"{author}-{name}", out var v) ? v : null);
    }

    private sealed class FakeFetcher : IFileFetcher
    {
        public Dictionary<string, byte[]> Files { get; } = new(); // by url
        public List<string> Fetched { get; } = new();

        public Task<string> FetchAsync(string url, string expectedSha256, string cacheFile, IProgress<(long Received, long? Total)>? progress, CancellationToken ct)
        {
            Fetched.Add(url);
            if (!Files.TryGetValue(url, out var bytes)) throw new HttpRequestException("404 " + url);
            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
            File.WriteAllBytes(cacheFile, bytes);
            return Task.FromResult(cacheFile);
        }
    }

    private (DataPaths, Profile, FakeTs, FakeFetcher, SyncExecutor) Setup()
    {
        var paths = new DataPaths(_tmp.Combine("data"));
        paths.EnsureCreated();
        var profile = new Profile("p", paths.ProfileDir("p"));
        var ts = new FakeTs { Dir = _tmp.Combine("tscache") };
        var fetcher = new FakeFetcher();
        return (paths, profile, ts, fetcher, new SyncExecutor(ts, fetcher, paths));
    }

    private static byte[] ModZip(string name, string version, string content = "dll", params string[] deps) =>
        ZipBuilder.Build(("manifest.json", ZipBuilder.ManifestJson(name, version, deps)), ("plugins/" + name + ".dll", content));

    private static string Sha(byte[] b) => FileUtil.Sha256(b);

    private static SyncManifest BaseManifest(int rev = 4) => new()
    {
        Revision = rev,
        Bepinex = new BepInExInfo { Package = "denikson-BepInExPack_Valheim", Version = "5.4.2360" },
    };

    private Task<SyncResult> Run(SyncExecutor ex, Profile p, SyncManifest m)
    {
        p.EnsureCreated();
        var plan = SyncPlanner.Plan(m, p.LoadState(), p);
        return ex.ExecuteAsync(p, m, plan, null, CancellationToken.None);
    }

    [Fact]
    public async Task FullSync_InstallsBepInExModPluginAndConfig_AndSetsSyncedRevision()
    {
        var (_, p, ts, fetcher, ex) = Setup();
        ts.Zips["denikson-BepInExPack_Valheim-5.4.2360"] = ZipBuilder.BepInExPack();
        ts.Zips["Auth-Mod-1.0.0"] = ModZip("Mod", "1.0.0");
        var pluginZip = ZipBuilder.Build(("manifest.json", ZipBuilder.ManifestJson("MyPlugin", "2.0.0")), ("plugins/MyPlugin/MyPlugin.dll", "p"));
        fetcher.Files["https://x/plugin.zip"] = pluginZip;
        var cfg = Encoding.UTF8.GetBytes("[A]\nk = 1\n");
        fetcher.Files["https://x/a.cfg"] = cfg;
        var m = BaseManifest();
        m.Mods.Add(new ManifestMod { Package = "Auth-Mod", Version = "1.0.0" });
        m.Plugins.Add(new ManifestPlugin { Name = "MyPlugin", Version = "2.0.0", Url = "https://x/plugin.zip", Sha256 = Sha(pluginZip) });
        m.Configs.Add(new ManifestConfig { File = "a.cfg", Mode = "force", Url = "https://x/a.cfg", Sha256 = Sha(cfg) });

        var result = await Run(ex, p, m);

        Assert.True(result.Success, string.Join("; ", result.Failed));
        Assert.True(p.HasBepInEx);
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "Auth-Mod", "Mod.dll")));
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "MyPlugin", "MyPlugin", "MyPlugin.dll")));
        Assert.Equal(cfg, File.ReadAllBytes(Path.Combine(p.ConfigDir, "a.cfg")));
        var s = p.LoadState();
        Assert.Equal(4, s.SyncedRevision);
        Assert.NotNull(s.SyncedAt);
        Assert.Equal("5.4.2360", s.BepInEx!.Version);
        Assert.Equal(ModSource.Manifest, s.Find("Auth-Mod")!.Source);
        // second plan is empty
        Assert.False(SyncPlanner.Plan(m, s, p).HasChanges);
    }

    [Fact]
    public async Task PluginInstall_StoresManifestShaAndVersionAndId()
    {
        var (_, p, ts, fetcher, ex) = Setup();
        ts.Zips["denikson-BepInExPack_Valheim-5.4.2360"] = ZipBuilder.BepInExPack();
        var pluginZip = ZipBuilder.Build(("manifest.json", ZipBuilder.ManifestJson("Whatever", "0.0.1")), ("plugins/Whatever/W.dll", "p"));
        fetcher.Files["https://x/Fajar-MyPlugin-2.0.0.zip"] = pluginZip;
        var m = BaseManifest();
        m.Plugins.Add(new ManifestPlugin { Name = "MyPlugin", Version = "2.0.0", Url = "https://x/Fajar-MyPlugin-2.0.0.zip", Sha256 = Sha(pluginZip) });

        await Run(ex, p, m);

        var e = p.LoadState().Find("MyPlugin")!;
        Assert.Equal("2.0.0", e.Version);
        Assert.Equal(Sha(pluginZip), e.Sha256);
        Assert.Equal(ModKind.Plugin, e.Kind);
        Assert.Equal(ModSource.Manifest, e.Source);
    }

    [Fact]
    public async Task FailedAction_LeavesSyncedRevisionUnchanged_ButKeepsSuccessfulInstalls()
    {
        var (_, p, ts, _, ex) = Setup();
        ts.Zips["denikson-BepInExPack_Valheim-5.4.2360"] = ZipBuilder.BepInExPack();
        // Auth-Mod zip missing -> failure
        var m = BaseManifest(7);
        m.Mods.Add(new ManifestMod { Package = "Auth-Mod", Version = "1.0.0" });

        var result = await Run(ex, p, m);

        Assert.False(result.Success);
        Assert.Single(result.Failed);
        var s = p.LoadState();
        Assert.Equal(0, s.SyncedRevision);
        Assert.Null(s.SyncedAt);
        Assert.NotNull(s.BepInEx); // successful step persisted
    }

    [Fact]
    public async Task NoChangesPlan_StillRecordsRevision()
    {
        var (_, p, _, _, ex) = Setup();
        p.EnsureCreated();
        var m = BaseManifest(9);
        var plan = new SyncPlan { ManifestRevision = 9, SyncedRevision = 0 };
        var result = await ex.ExecuteAsync(p, m, plan, null, CancellationToken.None);
        Assert.True(result.Success);
        Assert.Equal(9, p.LoadState().SyncedRevision);
    }

    [Fact]
    public async Task ForceConfigOverwrite_BacksUpOnlyOnce()
    {
        var (_, p, _, fetcher, ex) = Setup();
        p.EnsureCreated();
        var cfgDest = Path.Combine(p.ConfigDir, "a.cfg");
        File.WriteAllText(cfgDest, "user-version");
        var v1 = Encoding.UTF8.GetBytes("admin v1");
        var v2 = Encoding.UTF8.GetBytes("admin v2");
        fetcher.Files["https://x/a.cfg"] = v1;
        var m = BaseManifest();
        // BepInEx already present so only the config is planned
        Directory.CreateDirectory(p.CoreDir);
        File.WriteAllText(p.PreloaderDll, "x");
        var st = new ModsState();
        st.Mods.Add(new ModEntry { Id = "denikson-BepInExPack_Valheim", Kind = ModKind.BepInEx, Version = "5.4.2360" });
        p.SaveState(st);
        m.Configs.Add(new ManifestConfig { File = "a.cfg", Mode = "force", Url = "https://x/a.cfg", Sha256 = Sha(v1) });

        await Run(ex, p, m);

        var baks = Directory.GetFiles(p.ConfigDir, "a.cfg.bak-*");
        Assert.Single(baks);
        Assert.Equal("user-version", File.ReadAllText(baks[0]));
        Assert.Equal("admin v1", File.ReadAllText(cfgDest));
        Assert.True(p.LoadState().Config("a.cfg").BackedUp);

        // admin publishes v2; user edits again; second overwrite must not create another backup
        fetcher.Files["https://x/a.cfg"] = v2;
        m.Configs[0].Sha256 = Sha(v2);
        File.WriteAllText(cfgDest, "user edit 2");
        await Run(ex, p, m);

        Assert.Equal("admin v2", File.ReadAllText(cfgDest));
        Assert.Single(Directory.GetFiles(p.ConfigDir, "a.cfg.bak-*"));
    }

    [Fact]
    public async Task CreateConfig_WhenAbsent_MakesNoBackup()
    {
        var (_, p, _, fetcher, ex) = Setup();
        p.EnsureCreated();
        Directory.CreateDirectory(p.CoreDir);
        File.WriteAllText(p.PreloaderDll, "x");
        var st = new ModsState();
        st.Mods.Add(new ModEntry { Id = "denikson-BepInExPack_Valheim", Kind = ModKind.BepInEx, Version = "5.4.2360" });
        p.SaveState(st);
        var bytes = Encoding.UTF8.GetBytes("c");
        fetcher.Files["https://x/sub.cfg"] = bytes;
        var m = BaseManifest();
        m.Configs.Add(new ManifestConfig { File = "sub/n.cfg", Mode = "default", Url = "https://x/sub.cfg", Sha256 = Sha(bytes) });
        await Run(ex, p, m);
        Assert.Equal("c", File.ReadAllText(Path.Combine(p.ConfigDir, "sub", "n.cfg")));
        Assert.Empty(Directory.GetFiles(p.ConfigDir, "*.bak-*", SearchOption.AllDirectories));
    }

    private async Task<(Profile, FakeTs, SyncExecutor, SyncManifest)> InstalledModScenario()
    {
        var (_, p, ts, _, ex) = Setup();
        ts.Zips["denikson-BepInExPack_Valheim-5.4.2360"] = ZipBuilder.BepInExPack();
        ts.Zips["Auth-Mod-1.0.0"] = ZipBuilder.Build(("manifest.json", ZipBuilder.ManifestJson("Mod", "1.0.0")),
            ("plugins/old-file.dll", "old"));
        var m = BaseManifest(1);
        m.Mods.Add(new ManifestMod { Package = "Auth-Mod", Version = "1.0.0" });
        await Run(ex, p, m);
        return (p, ts, ex, m);
    }

    [Fact]
    public async Task Update_RemovesOldFolderBeforeInstallingNewVersion()
    {
        var (p, ts, ex, m) = await InstalledModScenario();
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "Auth-Mod", "old-file.dll")));
        ts.Zips["Auth-Mod-2.0.0"] = ZipBuilder.Build(("manifest.json", ZipBuilder.ManifestJson("Mod", "2.0.0")), ("plugins/new-file.dll", "new"));
        m.Revision = 2;
        m.Mods[0].Version = "2.0.0";

        var result = await Run(ex, p, m);

        Assert.True(result.Success, string.Join("; ", result.Failed));
        Assert.False(File.Exists(Path.Combine(p.PluginsDir, "Auth-Mod", "old-file.dll")));
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "Auth-Mod", "new-file.dll")));
        Assert.Equal("2.0.0", p.LoadState().Find("Auth-Mod")!.Version);
        Assert.Equal(2, p.LoadState().SyncedRevision);
    }

    [Fact]
    public async Task PluginUpdate_ReplacesOldFilesAndStoresNewSha()
    {
        var (_, p, ts, fetcher, ex) = Setup();
        ts.Zips["denikson-BepInExPack_Valheim-5.4.2360"] = ZipBuilder.BepInExPack();
        var z1 = ZipBuilder.Build(("P/P.dll", "v1"), ("P/gone.txt", "g"));
        var z2 = ZipBuilder.Build(("P/P.dll", "v2"));
        fetcher.Files["https://x/P1.zip"] = z1;
        fetcher.Files["https://x/P2.zip"] = z2;
        var m = BaseManifest(1);
        m.Plugins.Add(new ManifestPlugin { Name = "P", Version = "1.0.0", Url = "https://x/P1.zip", Sha256 = Sha(z1) });
        await Run(ex, p, m);
        m.Revision = 2;
        m.Plugins[0] = new ManifestPlugin { Name = "P", Version = "1.0.1", Url = "https://x/P2.zip", Sha256 = Sha(z2) };

        await Run(ex, p, m);

        Assert.Equal("v2", File.ReadAllText(Path.Combine(p.PluginsDir, "P", "P.dll")));
        Assert.False(File.Exists(Path.Combine(p.PluginsDir, "P", "gone.txt")));
        var e = p.LoadState().Find("P")!;
        Assert.Equal("1.0.1", e.Version);
        Assert.Equal(Sha(z2), e.Sha256);
    }

    [Fact]
    public async Task DisabledManifestMod_IsReEnabledBySync()
    {
        var (p, _, ex, m) = await InstalledModScenario();
        var s = p.LoadState();
        Install.ModToggler.SetEnabled(p, s.Find("Auth-Mod")!, false);
        p.SaveState(s);
        m.Revision = 2;
        await Run(ex, p, m);
        Assert.True(p.LoadState().Find("Auth-Mod")!.Enabled);
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "Auth-Mod", "old-file.dll")));
    }

    [Fact]
    public async Task MissingDependency_IsInstalledAtLatestVersion_AndRecorded()
    {
        var (_, p, ts, _, ex) = Setup();
        ts.Zips["denikson-BepInExPack_Valheim-5.4.2360"] = ZipBuilder.BepInExPack();
        ts.Zips["Auth-Mod-1.0.0"] = ModZip("Mod", "1.0.0", "d", "Lib-Dep-1.0.0", "denikson-BepInExPack_Valheim-5.4.2202");
        ts.Zips["Lib-Dep-3.1.4"] = ModZip("Dep", "3.1.4");
        ts.Latest["Lib-Dep"] = "3.1.4";
        var m = BaseManifest();
        m.Mods.Add(new ManifestMod { Package = "Auth-Mod", Version = "1.0.0" });

        var result = await Run(ex, p, m);

        Assert.True(result.Success, string.Join("; ", result.Failed));
        Assert.Equal(new[] { "Lib-Dep 3.1.4" }, result.DependenciesAdded.ToArray());
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "Lib-Dep", "Dep.dll")));
        var dep = p.LoadState().Find("Lib-Dep")!;
        Assert.Equal("3.1.4", dep.Version);
        Assert.Equal(ModSource.Manifest, dep.Source);
        Assert.DoesNotContain("denikson-BepInExPack_Valheim-5.4.2202", ts.Requested); // BepInExPack deps are skipped
        // not reported as off-manifest afterwards
        Assert.Empty(SyncPlanner.OffManifest(m, p.LoadState()));
    }

    [Fact]
    public async Task DependencyAlreadyInstalledByUser_IsNotReinstalled()
    {
        var (_, p, ts, _, ex) = Setup();
        ts.Zips["denikson-BepInExPack_Valheim-5.4.2360"] = ZipBuilder.BepInExPack();
        ts.Zips["Auth-Mod-1.0.0"] = ModZip("Mod", "1.0.0", "d", "Lib-Dep-1.0.0");
        p.EnsureCreated();
        var st = new ModsState();
        st.Mods.Add(new ModEntry { Id = "Lib-Dep", Version = "9.9.9", Kind = ModKind.Package, Source = ModSource.Thunderstore, Folders = { "BepInEx/plugins/Lib-Dep" } });
        Directory.CreateDirectory(Path.Combine(p.PluginsDir, "Lib-Dep"));
        p.SaveState(st);
        var m = BaseManifest();
        m.Mods.Add(new ManifestMod { Package = "Auth-Mod", Version = "1.0.0" });

        var result = await Run(ex, p, m);

        Assert.Empty(result.DependenciesAdded);
        Assert.DoesNotContain(ts.Requested, r => r.StartsWith("Lib-Dep"));
        Assert.Equal("9.9.9", p.LoadState().Find("Lib-Dep")!.Version);
        Assert.Equal(ModSource.Thunderstore, p.LoadState().Find("Lib-Dep")!.Source);
    }

    [Fact]
    public async Task Sync_DoesNotTouchOffManifestMods()
    {
        var (_, p, ts, _, ex) = Setup();
        ts.Zips["denikson-BepInExPack_Valheim-5.4.2360"] = ZipBuilder.BepInExPack();
        p.EnsureCreated();
        var extraDll = Path.Combine(p.PluginsDir, "User-Extra", "x.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(extraDll)!);
        File.WriteAllText(extraDll, "mine");
        var st = new ModsState();
        st.Mods.Add(new ModEntry { Id = "User-Extra", Version = "3.0.0", Kind = ModKind.Package, Source = ModSource.Thunderstore, Folders = { "BepInEx/plugins/User-Extra" } });
        p.SaveState(st);

        var result = await Run(ex, p, BaseManifest(5));

        Assert.True(result.Success);
        Assert.Equal("mine", File.ReadAllText(extraDll));
        var e = p.LoadState().Find("User-Extra")!;
        Assert.True(e.Enabled);
        Assert.Equal("3.0.0", e.Version);
        Assert.DoesNotContain(ts.Requested, r => r.StartsWith("User-Extra"));
    }

    [Fact]
    public async Task Cancellation_Throws_AndStillPersistsState()
    {
        var (_, p, ts, _, ex) = Setup();
        ts.Zips["denikson-BepInExPack_Valheim-5.4.2360"] = ZipBuilder.BepInExPack();
        var m = BaseManifest(3);
        p.EnsureCreated();
        var plan = SyncPlanner.Plan(m, p.LoadState(), p);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ex.ExecuteAsync(p, m, plan, null, cts.Token));
        Assert.Equal(0, p.LoadState().SyncedRevision);
    }

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(2048L, "2 KB")]
    [InlineData(5L * 1024 * 1024, "5.0 MB")]
    public void FormatBytes_UsesHumanUnits(long bytes, string expected) => Assert.Equal(expected, SyncExecutor.FormatBytes(bytes));
}
