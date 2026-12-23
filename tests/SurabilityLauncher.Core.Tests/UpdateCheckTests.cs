using System.Net;
using System.Text;
using SurabilityLauncher.Core.Cli;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Platform;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Services;
using SurabilityLauncher.Core.Tests.Support;
using SurabilityLauncher.Core.Updates;
using SurabilityLauncher.Core.Util;
using Xunit;

namespace SurabilityLauncher.Core.Tests;

public class LooseVersionTests
{
    [Theory]
    [InlineData("1.2.4", "1.2.3", 1)]
    [InlineData("1.10.0", "1.9.9", 1)]
    [InlineData("1.2", "1.2.0", 0)]
    [InlineData("v1.2.3", "1.2.3", 0)]
    [InlineData("1.2.3+build.7", "1.2.3", 0)]
    [InlineData("1.2.3", "1.2.3-beta", 1)]          // release beats its pre-release
    [InlineData("1.2.3-beta.2", "1.2.3-beta.10", -1)] // numeric identifiers compare as numbers
    [InlineData("1.2.3-alpha", "1.2.3-beta", -1)]
    [InlineData("1.2.3-rc.1", "1.2.3-rc", 1)]        // longer pre-release wins when the prefix is equal
    [InlineData("1.2.3-1", "1.2.3-alpha", -1)]       // numeric sorts before alphanumeric
    [InlineData("7.6.3", "7.5.7", 1)]
    [InlineData("0.0.1", "0.0.0.9", 1)]
    public void Compare(string a, string b, int expected) => Assert.Equal(expected, Math.Sign(LooseVersion.Compare(a, b)!.Value));

    [Theory]
    [InlineData("latest", "1.0.0")]
    [InlineData("1.0.0", "?")]
    [InlineData("", "1.0.0")]
    [InlineData(null, "1.0.0")]
    [InlineData("1.0.0", null)]
    [InlineData("1.x.0", "1.0.0")]
    [InlineData("1.0.0-", "1.0.0")]
    [InlineData("1.2.3.4.5", "1.0.0")]
    [InlineData("-1.0.0", "1.0.0")]
    public void Compare_OddStrings_AreNotVersions(string? a, string? b)
    {
        Assert.Null(LooseVersion.Compare(a, b));
        Assert.False(LooseVersion.IsNewer(a, b));
    }
}

public class UpdateReportTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private static string Sha(string s) => FileUtil.Sha256(Encoding.UTF8.GetBytes(s));

    internal static SyncManifest Manifest(int rev = 2, string pov = "7.6.3", string ringsVer = "1.1.0") => new()
    {
        Revision = rev,
        Notes = "r2: Path of Valheiman 7.5.7 -> 7.6.3",
        Bepinex = new BepInExInfo { Package = "denikson-BepInExPack_Valheim", Version = "5.4.2360" },
        Mods =
        {
            new ManifestMod { Package = "treextr-PathOfValheiman", Version = pov },
            new ManifestMod { Package = "ValheimModding-Jotunn", Version = "2.30.3" },
        },
        Plugins =
        {
            new ManifestPlugin { Name = "PovEpicRings", Version = ringsVer, Url = "https://x/r.zip", Sha256 = Sha("rings") },
            new ManifestPlugin { Name = "PovLevelStars", Version = "1.0.0", Url = "https://x/s.zip", Sha256 = Sha("stars") },
        },
        Configs = { new ManifestConfig { File = "treextr.pathofvalheiman.cfg", Mode = "force", Url = "https://x/c.cfg", Sha256 = Sha("cfg") } },
    };

    /// <summary>A profile synced at r1: PoV 7.5.7, rings 1.0.0, plus an off-manifest mod and a mod dropped from the manifest.</summary>
    internal static (Profile, ModsState) ProfileAtR1(TempDir tmp)
    {
        var p = ZipBuilder.NewProfile(tmp, "Surability");
        Directory.CreateDirectory(p.CoreDir);
        File.WriteAllText(p.PreloaderDll, "x");
        File.WriteAllText(Path.Combine(p.ConfigDir, "treextr.pathofvalheiman.cfg"), "cfg");
        var s = new ModsState { SyncedRevision = 1 };
        s.Mods.Add(new ModEntry { Id = "denikson-BepInExPack_Valheim", Kind = ModKind.BepInEx, Version = "5.4.2360", Source = ModSource.Manifest });
        void Pkg(string id, string ver, ModSource src)
        {
            Directory.CreateDirectory(Path.Combine(p.PluginsDir, id));
            s.Mods.Add(new ModEntry { Id = id, Kind = ModKind.Package, Version = ver, Source = src, Folders = { $"BepInEx/plugins/{id}" } });
        }
        Pkg("treextr-PathOfValheiman", "7.5.7", ModSource.Manifest);
        Pkg("ValheimModding-Jotunn", "2.30.3", ModSource.Manifest);
        Pkg("Old-DroppedMod", "1.0.0", ModSource.Manifest);
        Pkg("ValheimModding-JsonDotNET", "13.0.4", ModSource.Manifest); // dependency pulled in by Sync, not pinned
        Pkg("Friend-ExtraMod", "2.0.0", ModSource.Thunderstore);
        void Plugin(string name, string ver, string sha)
        {
            Directory.CreateDirectory(Path.Combine(p.PluginsDir, name));
            s.Mods.Add(new ModEntry { Id = name, Name = name, Kind = ModKind.Plugin, Version = ver, Sha256 = sha, Source = ModSource.Manifest, Folders = { $"BepInEx/plugins/{name}" } });
        }
        Plugin("PovEpicRings", "1.0.0", Sha("rings"));
        Plugin("PovLevelStars", "1.0.0", Sha("stars"));
        s.Find("treextr-PathOfValheiman")!.Dependencies.Add("ValheimModding-JsonDotNET-13.0.4");
        p.SaveState(s);
        return (p, s);
    }

    [Fact]
    public void ComposeManifest_ProfileBehind_ListsNotesChangesPluginsAndRemoved()
    {
        var (p, s) = ProfileAtR1(_tmp);
        var info = UpdateReport.ComposeManifest(Manifest(), s, p);

        Assert.True(info.IsBehind);
        Assert.True(info.NeedsAttention);
        Assert.Equal(2, info.RemoteRevision);
        Assert.Equal(1, info.ProfileRevision);
        Assert.Equal("r2: Path of Valheiman 7.5.7 -> 7.6.3", info.Notes);
        Assert.Equal(new[] { "Update treextr-PathOfValheiman 7.5.7 → 7.6.3" }, info.Changes);
        var plugin = Assert.Single(info.PluginChanges);
        Assert.Equal("Plugin PovEpicRings 1.0.0 → 1.1.0", plugin.Describe());
        Assert.Equal(new[] { "Old-DroppedMod 1.0.0" }, info.Removed);
    }

    [Fact]
    public void ComposeManifest_SameRevisionAndUpToDate_NeedsNoAttention()
    {
        var (p, s) = ProfileAtR1(_tmp);
        s.SyncedRevision = 2;
        s.Find("treextr-PathOfValheiman")!.Version = "7.6.3";
        s.Find("PovEpicRings")!.Version = "1.1.0";
        var info = UpdateReport.ComposeManifest(Manifest(), s, p);
        Assert.False(info.IsBehind);
        Assert.False(info.NeedsAttention);
        Assert.Empty(info.Changes);
        Assert.Empty(info.PluginChanges);
    }

    [Fact]
    public void ComposeManifest_ChangedForcedConfig_IsListedButNotAPackageChange()
    {
        var (p, s) = ProfileAtR1(_tmp);
        s.SyncedRevision = 2;
        s.Find("treextr-PathOfValheiman")!.Version = "7.6.3";
        s.Find("PovEpicRings")!.Version = "1.1.0";
        File.WriteAllText(Path.Combine(p.ConfigDir, "treextr.pathofvalheiman.cfg"), "edited by BepInEx");
        var info = UpdateReport.ComposeManifest(Manifest(), s, p);
        Assert.Equal(new[] { "Timpa config treextr.pathofvalheiman.cfg (mode force)" }, info.Changes);
        Assert.False(info.NeedsAttention);
    }

    [Fact]
    public void ComposeManifest_PluginFileChangedOrMissing_DescribedPerPlugin()
    {
        var (p, s) = ProfileAtR1(_tmp);
        s.Find("PovLevelStars")!.Sha256 = Sha("older build");
        Directory.Delete(Path.Combine(p.PluginsDir, "PovEpicRings"));
        var info = UpdateReport.ComposeManifest(Manifest(), s, p);
        Assert.Equal(new[] { "Plugin PovEpicRings 1.1.0 (belum terpasang)", "Plugin PovLevelStars 1.0.0 (file berubah)" },
            info.PluginChanges.Select(c => c.Describe()).ToArray());
    }

    private static Dictionary<string, TsLatest> Online(params (string Id, string? Ver)[] items) =>
        items.ToDictionary(i => i.Id, i => new TsLatest(i.Ver, $"desc {i.Id}\nsecond line", null), StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void CompareThunderstore_ManifestModsUsePin_OffManifestUseInstalled()
    {
        var (_, s) = ProfileAtR1(_tmp);
        var online = Online(
            ("treextr-PathOfValheiman", "7.7.0"),   // pinned 7.6.3 in the manifest (installed 7.5.7 is irrelevant)
            ("ValheimModding-Jotunn", "2.30.3"),    // same as pin → nothing
            ("Friend-ExtraMod", "2.1.0"),           // off manifest, installed 2.0.0
            ("ValheimModding-JsonDotNET", "13.1.0"), // dependency installed by Sync
            ("denikson-BepInExPack_Valheim", "5.4.2400"));

        var list = UpdateReport.CompareThunderstore(s, Manifest(), online);

        Assert.Equal(new[] { "denikson-BepInExPack_Valheim", "treextr-PathOfValheiman", "ValheimModding-JsonDotNET", "Friend-ExtraMod" },
            list.Select(u => u.Id).ToArray());
        var pov = list.Single(u => u.Id == "treextr-PathOfValheiman");
        Assert.Equal(("7.6.3", "7.7.0", true, false), (pov.CurrentVersion, pov.LatestVersion, pov.InManifest, pov.CanUpdate));
        Assert.Equal("desc treextr-PathOfValheiman", pov.Description);
        Assert.Equal("https://thunderstore.io/c/valheim/p/treextr/PathOfValheiman/", pov.PackageUrl);
        var extra = list.Single(u => u.Id == "Friend-ExtraMod");
        Assert.Equal(("2.0.0", "2.1.0", false, true), (extra.CurrentVersion, extra.LatestVersion, extra.InManifest, extra.CanUpdate));
        var dep = list.Single(u => u.Id == "ValheimModding-JsonDotNET");
        Assert.True(dep.InManifest);
        Assert.False(dep.CanUpdate);
    }

    [Fact]
    public void CompareThunderstore_Admin_ManifestModsUpdatableAgainstInstalledVersion_FriendLocked()
    {
        var (_, s) = ProfileAtR1(_tmp);
        var online = Online(("treextr-PathOfValheiman", "7.7.0"), ("ValheimModding-JsonDotNET", "13.1.0"), ("denikson-BepInExPack_Valheim", "5.4.2400"));

        var friend = UpdateReport.CompareThunderstore(s, Manifest(), online, admin: false);
        Assert.All(friend, u => Assert.False(u.CanUpdate));
        Assert.Equal("7.6.3", friend.Single(u => u.Id == "treextr-PathOfValheiman").CurrentVersion);

        var admin = UpdateReport.CompareThunderstore(s, Manifest(), online, admin: true);
        var pov = admin.Single(u => u.Id == "treextr-PathOfValheiman");
        Assert.Equal(("7.5.7", "7.7.0", "7.6.3", true, true), (pov.CurrentVersion, pov.LatestVersion, pov.ManifestVersion, pov.InManifest, pov.CanUpdate));
        Assert.True(admin.Single(u => u.Id == "ValheimModding-JsonDotNET").CanUpdate); // Sync-installed dependency
        Assert.False(admin.Single(u => u.Id == "denikson-BepInExPack_Valheim").CanUpdate); // never by hand
    }

    [Fact]
    public void CompareThunderstore_Admin_LocalAlreadyAtLatest_NoEntry_EvenThoughManifestIsBehind()
    {
        var (_, s) = ProfileAtR1(_tmp);
        s.Find("treextr-PathOfValheiman")!.Version = "7.7.0";
        Assert.DoesNotContain(UpdateReport.CompareThunderstore(s, Manifest(), Online(("treextr-PathOfValheiman", "7.7.0")), admin: true),
            u => u.Id == "treextr-PathOfValheiman");
        Assert.Contains(UpdateReport.CompareThunderstore(s, Manifest(), Online(("treextr-PathOfValheiman", "7.7.0")), admin: false),
            u => u.Id == "treextr-PathOfValheiman");
    }

    [Fact]
    public void CompareThunderstore_Admin_WithoutManifest_StillNothingUpdatable()
    {
        var (_, s) = ProfileAtR1(_tmp);
        var list = UpdateReport.CompareThunderstore(s, null, Online(("treextr-PathOfValheiman", "7.7.0")), admin: true);
        Assert.All(list, u => Assert.False(u.CanUpdate));
    }

    [Fact]
    public void ComposeManifest_Admin_LocalUpdateAheadOfManifest_IsNotAttentionOrDowngrade()
    {
        var (p, s) = ProfileAtR1(_tmp);
        s.SyncedRevision = 2;
        s.Find("treextr-PathOfValheiman")!.Version = "7.6.6"; // admin updated locally, manifest still 7.6.3
        s.Find("PovEpicRings")!.Version = "1.1.0";
        var admin = UpdateReport.ComposeManifest(Manifest(), s, p, admin: true);
        Assert.False(admin.NeedsAttention);
        Assert.Empty(admin.Changes);
        var friend = UpdateReport.ComposeManifest(Manifest(), s, p);
        Assert.True(friend.NeedsAttention); // a friend at 7.6.6 must go back to the server's 7.6.3
        Assert.Equal(new[] { "Update treextr-PathOfValheiman 7.6.6 → 7.6.3" }, friend.Changes);
    }

    [Fact]
    public void CompareThunderstore_SkipsOwnPluginsUnknownAndOddVersions()
    {
        var (_, s) = ProfileAtR1(_tmp);
        var online = Online(("PovEpicRings", "9.9.9"), ("Friend-ExtraMod", "latest"), ("treextr-PathOfValheiman", null));
        Assert.Empty(UpdateReport.CompareThunderstore(s, Manifest(), online));
    }

    [Fact]
    public void CompareThunderstore_PreReleaseIsNotNewerThanRelease()
    {
        var (_, s) = ProfileAtR1(_tmp);
        Assert.Empty(UpdateReport.CompareThunderstore(s, Manifest(), Online(("Friend-ExtraMod", "2.0.0-beta.3"))));
        Assert.Single(UpdateReport.CompareThunderstore(s, Manifest(), Online(("Friend-ExtraMod", "2.0.1-beta.1"))));
    }

    [Fact]
    public void CompareThunderstore_WithoutManifest_ComparesInstalledVersions()
    {
        var (_, s) = ProfileAtR1(_tmp);
        var list = UpdateReport.CompareThunderstore(s, null, Online(("treextr-PathOfValheiman", "7.6.3"), ("Friend-ExtraMod", "2.1.0")));
        Assert.Equal("7.5.7", list.Single(u => u.Id == "treextr-PathOfValheiman").CurrentVersion);
        // No manifest known (offline first run): can't tell what the server pins, so nothing gets an Update button.
        Assert.All(list, u => Assert.False(u.CanUpdate));
    }

    [Fact]
    public void BepInExPack_IsNeverUpdatableByHand()
    {
        var (_, s) = ProfileAtR1(_tmp);
        s.Find("denikson-BepInExPack_Valheim")!.Source = ModSource.Thunderstore;
        var m = Manifest();
        m.Bepinex.Package = "other-Pack"; // not pinned either
        var u = Assert.Single(UpdateReport.CompareThunderstore(s, m, Online(("denikson-BepInExPack_Valheim", "5.4.2400"))));
        Assert.False(u.InManifest);
        Assert.False(u.CanUpdate);
    }
}

public class UpdateCheckServiceTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DataPaths _paths;
    private readonly FakeHandler _http = new();
    private DateTimeOffset _now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    public UpdateCheckServiceTests()
    {
        _paths = new DataPaths(_tmp.Combine("data"));
        _paths.EnsureCreated();
        _http.Respond("api/experimental/package/treextr/PathOfValheiman/", Pkg("7.7.0"));
        _http.Respond("api/experimental/package/ValheimModding/Jotunn/", Pkg("2.30.3"));
        _http.Respond("api/experimental/package/ValheimModding/JsonDotNET/", Pkg("13.0.4"));
        _http.Respond("api/experimental/package/denikson/BepInExPack_Valheim/", Pkg("5.4.2360"));
        _http.Respond("api/experimental/package/Friend/ExtraMod/", Pkg("2.1.0"));
        _http.Respond("api/experimental/package/Old/DroppedMod/", HttpStatusCode.NotFound, "{}");
        _http.Respond("releases/latest", """
            {"tag_name":"v0.1.2","html_url":"https://github.com/mfsuada/surability-launcher/releases/tag/v0.1.2",
             "assets":[{"name":"SHA256SUMS.txt","browser_download_url":"https://x/sums"},
                       {"name":"SurabilityLauncher-win-x64.exe","browser_download_url":"https://x/exe"}]}
            """);
    }

    public void Dispose() => _tmp.Dispose();

    private static string Pkg(string latest) =>
        "{\"full_name\":\"x\",\"package_url\":\"https://thunderstore.io/c/valheim/p/x/y/\",\"latest\":{\"version_number\":\"" + latest + "\",\"description\":\"Changelog: fixes\"}}";

    private UpdateCheckService Service(string current = "0.1.1") =>
        new(new HttpClient(_http), _paths, current, () => _now)
        {
            ThunderstoreApiBase = "https://ts.test/api/experimental/package/",
            ThunderstoreIndexUrl = "https://ts.test/c/valheim/api/v1/package/",
            ReleaseApiUrl = "https://gh.test/repos/o/r/releases/latest",
            Delay = (d, _) => { lock (_waits) _waits.Add(d); return Task.CompletedTask; },
        };

    private readonly List<TimeSpan> _waits = new();

    private UpdateCheckRequest Request(Profile p, bool admin = false, bool force = false) =>
        new(p, new ManifestFetchResult(UpdateReportTests.Manifest(), false, null), admin, force);

    [Fact]
    public async Task Check_ComposesAllFourSections()
    {
        var (p, _) = UpdateReportTests.ProfileAtR1(_tmp);
        var r = await Service().CheckAsync(Request(p), CancellationToken.None);

        Assert.True(r.Manifest!.IsBehind);
        Assert.Single(r.Manifest.PluginChanges);
        Assert.Equal(new[] { "treextr-PathOfValheiman", "Friend-ExtraMod" }, r.Thunderstore.Select(t => t.Id).ToArray());
        Assert.Equal("Changelog: fixes", r.Thunderstore[0].Description);
        Assert.Equal(new LauncherRelease("0.1.2", "https://github.com/mfsuada/surability-launcher/releases/tag/v0.1.2", "https://x/exe"), r.Launcher);
        Assert.Empty(r.Errors);
        Assert.False(r.FromCache);
        Assert.Equal(1 + 2 + 1, r.Count); // manifest (plugin change included) + 2 Thunderstore + launcher
        Assert.Equal("Surability", r.ProfileName);
    }

    [Fact]
    public async Task Check_FriendManifestModsLocked_AdminManifestModsUpdatable()
    {
        var (p, _) = UpdateReportTests.ProfileAtR1(_tmp);
        var friend = await Service().CheckAsync(Request(p, admin: false), CancellationToken.None);
        var admin = await Service().CheckAsync(Request(p, admin: true), CancellationToken.None);
        Assert.False(friend.IsAdmin);
        Assert.True(admin.IsAdmin);
        Assert.All(friend.Thunderstore.Where(t => t.InManifest), t => Assert.False(t.CanUpdate));
        var pov = admin.Thunderstore.Single(t => t.Id == "treextr-PathOfValheiman");
        Assert.True(pov.CanUpdate);
        Assert.Equal(("7.5.7", "7.6.3"), (pov.CurrentVersion, pov.ManifestVersion)); // admin compares the installed version
        Assert.True(admin.Thunderstore.Single(t => t.Id == "Friend-ExtraMod").CanUpdate);
    }

    [Fact]
    public async Task Check_LauncherUpToDate_NoLauncherSection()
    {
        var (p, _) = UpdateReportTests.ProfileAtR1(_tmp);
        Assert.Null((await Service("0.1.2").CheckAsync(Request(p), CancellationToken.None)).Launcher);
    }

    [Fact]
    public async Task Cache_ReusedWithin30Minutes_RefetchedAfterExpiry_ForceBypasses()
    {
        var (p, _) = UpdateReportTests.ProfileAtR1(_tmp);
        var svc = Service();
        await svc.CheckAsync(Request(p), CancellationToken.None);
        var first = _http.Calls;
        Assert.Equal(6 + 1, first); // 6 Thunderstore packages + 1 release

        _now += TimeSpan.FromMinutes(29);
        var cached = await svc.CheckAsync(Request(p), CancellationToken.None);
        Assert.Equal(first, _http.Calls);
        Assert.True(cached.FromCache);
        Assert.Equal(2, cached.Thunderstore.Count);
        Assert.NotNull(cached.Launcher);

        var forced = await svc.CheckAsync(Request(p, force: true), CancellationToken.None);
        Assert.Equal(first * 2, _http.Calls);
        Assert.False(forced.FromCache);

        _now += TimeSpan.FromMinutes(31);
        await svc.CheckAsync(Request(p), CancellationToken.None);
        Assert.Equal(first * 3, _http.Calls);
    }

    [Fact]
    public async Task Cache_SurvivesNewServiceInstance_AndOnlyMissingPackagesAreFetched()
    {
        var (p, s) = UpdateReportTests.ProfileAtR1(_tmp);
        await Service().CheckAsync(Request(p), CancellationToken.None);
        var before = _http.Calls;
        s.Mods.Add(new ModEntry { Id = "New-Mod", Kind = ModKind.Package, Version = "1.0.0", Source = ModSource.Thunderstore });
        p.SaveState(s);
        _http.Respond("api/experimental/package/New/Mod/", Pkg("1.0.1"));

        var r = await Service().CheckAsync(Request(p), CancellationToken.None);
        Assert.Equal(before + 1, _http.Calls);
        Assert.Contains(r.Thunderstore, t => t.Id == "New-Mod");
    }

    [Fact]
    public async Task NetworkFailure_BecomesErrorText_KeepsStaleData_AndRetriesNextTime()
    {
        var (p, _) = UpdateReportTests.ProfileAtR1(_tmp);
        var svc = Service();
        await svc.CheckAsync(Request(p), CancellationToken.None);
        _now += TimeSpan.FromMinutes(31);
        _http.FailAll = true;

        var r = await svc.CheckAsync(Request(p), CancellationToken.None);
        Assert.Contains(r.Errors, e => e.StartsWith("Thunderstore:"));
        Assert.Contains(r.Errors, e => e.StartsWith("rilis launcher:"));
        Assert.Equal(2, r.Thunderstore.Count); // stale cache still shown
        Assert.NotNull(r.Launcher);

        _http.FailAll = false;
        var calls = _http.Calls;
        var again = await svc.CheckAsync(Request(p), CancellationToken.None);
        Assert.True(_http.Calls > calls); // failed refresh did not reset the 30-minute window
        Assert.Empty(again.Errors);
    }

    [Fact]
    public async Task Cache_EntriesExpirePerPackage_SoAnotherProfileNeverGetsOldData()
    {
        var (a, _) = UpdateReportTests.ProfileAtR1(_tmp);
        var b = ZipBuilder.NewProfile(_tmp, "Other");
        var bs = new ModsState();
        bs.Mods.Add(new ModEntry { Id = "Friend-ExtraMod", Kind = ModKind.Package, Version = "2.0.0", Source = ModSource.Thunderstore });
        b.SaveState(bs);
        var svc = Service();
        await svc.CheckAsync(Request(a), CancellationToken.None);           // 10:00 all of A
        _now += TimeSpan.FromHours(2);
        var a2 = new ModsState();
        a2.Mods.Add(new ModEntry { Id = "ValheimModding-Jotunn", Kind = ModKind.Package, Version = "2.30.3", Source = ModSource.Manifest });
        a.SaveState(a2);
        await svc.CheckAsync(Request(a), CancellationToken.None);           // 12:00 only Jotunn (+ release)
        var calls = _http.Calls;

        var r = await svc.CheckAsync(Request(b), CancellationToken.None);   // ExtraMod is from 10:00 → refetched
        Assert.Equal(calls + 1, _http.Calls);
        Assert.False(r.FromCache);
    }

    [Fact]
    public async Task OddJsonShape_FromThunderstore_IsAnErrorNotAnException()
    {
        var (p, _) = UpdateReportTests.ProfileAtR1(_tmp);
        _http.Respond("api/experimental/package/Friend/ExtraMod/", "{\"latest\":{\"version_number\":123}}");
        _http.Respond("api/experimental/package/ValheimModding/Jotunn/", "[]");
        var r = await Service().CheckAsync(Request(p), CancellationToken.None);
        Assert.Contains(r.Errors, e => e.StartsWith("Thunderstore: 2 paket gagal dicek"));
        Assert.Single(r.Thunderstore); // PoV still reported
    }

    [Fact]
    public async Task ManifestFetchError_IsReported()
    {
        var (p, _) = UpdateReportTests.ProfileAtR1(_tmp);
        var r = await Service().CheckAsync(new UpdateCheckRequest(p, new ManifestFetchResult(null, false, "No such host"), false, false), CancellationToken.None);
        Assert.Null(r.Manifest);
        Assert.Contains("manifest: No such host", r.Errors);
    }

    [Fact]
    public async Task FreshCommunityIndex_IsUsedInsteadOfPerPackageCalls()
    {
        var (p, _) = UpdateReportTests.ProfileAtR1(_tmp);
        File.WriteAllText(_paths.ThunderstoreIndexFile, """
            [
              {"name":"PathOfValheiman","full_name":"treextr-PathOfValheiman","owner":"treextr","package_url":"https://ts/pov/",
               "versions":[{"version_number":"7.8.0","description":"newest"},{"version_number":"7.6.3"}]},
              {"name":"ExtraMod","full_name":"Friend-ExtraMod","versions":[{"version_number":"2.0.0"}]},
              {"name":"Jotunn","full_name":"ValheimModding-Jotunn","versions":[{"version_number":"2.30.3"}]},
              {"name":"JsonDotNET","full_name":"ValheimModding-JsonDotNET","versions":[{"version_number":"13.0.4"}]},
              {"name":"BepInExPack_Valheim","full_name":"denikson-BepInExPack_Valheim","versions":[{"version_number":"5.4.2360"}]},
              {"name":"Unrelated","full_name":"Some-Unrelated","versions":[{"version_number":"1.0.0"}]}
            ]
            """);
        File.SetLastWriteTimeUtc(_paths.ThunderstoreIndexFile, _now.UtcDateTime.AddHours(-2));

        var r = await Service().CheckAsync(Request(p), CancellationToken.None);
        // Only Old-DroppedMod is missing from the index → one API call, plus the release.
        Assert.Equal(2, _http.Calls);
        var pov = Assert.Single(r.Thunderstore);
        Assert.Equal(("7.8.0", "newest", "https://ts/pov/"), (pov.LatestVersion, pov.Description, pov.PackageUrl));
    }

    [Fact]
    public async Task StaleCommunityIndex_IsIgnored()
    {
        var (p, _) = UpdateReportTests.ProfileAtR1(_tmp);
        File.WriteAllText(_paths.ThunderstoreIndexFile, "[]");
        File.SetLastWriteTimeUtc(_paths.ThunderstoreIndexFile, _now.UtcDateTime.AddDays(-2));
        await Service().CheckAsync(Request(p), CancellationToken.None);
        Assert.Equal(7, _http.Calls);
    }

    private const string IndexJson = """
        [
          {"name":"PathOfValheiman","full_name":"treextr-PathOfValheiman","package_url":"https://ts/pov/","versions":[{"version_number":"7.8.0"}]},
          {"name":"ExtraMod","full_name":"Friend-ExtraMod","versions":[{"version_number":"2.0.0"}]},
          {"name":"Jotunn","full_name":"ValheimModding-Jotunn","versions":[{"version_number":"2.30.3"}]},
          {"name":"JsonDotNET","full_name":"ValheimModding-JsonDotNET","versions":[{"version_number":"13.0.4"}]},
          {"name":"BepInExPack_Valheim","full_name":"denikson-BepInExPack_Valheim","versions":[{"version_number":"5.4.2360"}]}
        ]
        """;

    [Fact]
    public async Task MissingIndex_IsDownloadedOnce_ThenOnlyMissingPackagesUseTheApi()
    {
        var (p, _) = UpdateReportTests.ProfileAtR1(_tmp);
        _http.Respond("c/valheim/api/v1/package/", IndexJson);
        var svc = Service();
        var r = await svc.CheckAsync(Request(p), CancellationToken.None);

        Assert.Equal(1, _http.IndexCalls);
        Assert.Equal(1 + 1, _http.Calls); // Old-DroppedMod (not in the index) + release
        Assert.True(File.Exists(_paths.ThunderstoreIndexFile));
        Assert.Equal("7.8.0", r.Thunderstore.Single(t => t.Id == "treextr-PathOfValheiman").LatestVersion);

        await svc.CheckAsync(Request(p, force: true), CancellationToken.None);
        Assert.Equal(1, _http.IndexCalls); // < 1 day old: reused, not downloaded again
    }

    [Fact]
    public async Task IndexDownloadFails_FallsBackToApi_AndDoesNotRetryTheDownloadEveryCheck()
    {
        var (p, _) = UpdateReportTests.ProfileAtR1(_tmp);
        var svc = Service(); // no index route → 404
        var r = await svc.CheckAsync(Request(p), CancellationToken.None);
        Assert.Equal(1, _http.IndexCalls);
        Assert.Equal(6 + 1, _http.Calls);
        Assert.Empty(r.Errors);

        await svc.CheckAsync(Request(p, force: true), CancellationToken.None);
        Assert.Equal(1, _http.IndexCalls);
    }

    [Fact]
    public async Task PerPackageApi_NeverMoreThanTwoInFlight()
    {
        var (p, s) = UpdateReportTests.ProfileAtR1(_tmp);
        for (var i = 0; i < 20; i++)
        {
            s.Mods.Add(new ModEntry { Id = $"Bulk-Mod{i}", Kind = ModKind.Package, Version = "1.0.0", Source = ModSource.Thunderstore });
            _http.Respond($"api/experimental/package/Bulk/Mod{i}/", Pkg("1.0.0"));
        }
        p.SaveState(s);
        _http.Latency = TimeSpan.FromMilliseconds(15);
        await Service().CheckAsync(Request(p), CancellationToken.None);
        Assert.Equal(26 + 1, _http.Calls);
        Assert.InRange(_http.MaxInFlight, 1, UpdateCheckService.Parallel);
    }

    [Fact]
    public async Task Http429_WaitsRetryAfter_ThenSucceeds()
    {
        var (p, _) = UpdateReportTests.ProfileAtR1(_tmp);
        _http.Throttle("api/experimental/package/treextr/PathOfValheiman/",
            (HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(7)), (HttpStatusCode.TooManyRequests, null));
        var r = await Service().CheckAsync(Request(p), CancellationToken.None);

        Assert.Empty(r.Errors);
        Assert.Equal("7.7.0", r.Thunderstore.Single(t => t.Id == "treextr-PathOfValheiman").LatestVersion);
        Assert.Equal(new[] { TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(4) }, _waits); // Retry-After honoured, else 2 s << attempt
        Assert.Equal(6 + 2 + 1, _http.Calls);
    }

    [Fact]
    public async Task Http429_HugeRetryAfter_IsCapped()
    {
        var (p, _) = UpdateReportTests.ProfileAtR1(_tmp);
        _http.Throttle("api/experimental/package/Friend/ExtraMod/", (HttpStatusCode.TooManyRequests, TimeSpan.FromHours(1)));
        await Service().CheckAsync(Request(p), CancellationToken.None);
        Assert.Equal(new[] { UpdateCheckService.MaxRetryWait }, _waits);
    }

    [Fact]
    public async Task Http429_PersistsBeyondRetries_StopsRemainingLookups_ReportsError()
    {
        var (p, _) = UpdateReportTests.ProfileAtR1(_tmp);
        var all = Enumerable.Repeat((HttpStatusCode.TooManyRequests, (TimeSpan?)TimeSpan.FromSeconds(1)), 10).ToArray();
        foreach (var url in new[] { "treextr/PathOfValheiman/", "ValheimModding/Jotunn/", "ValheimModding/JsonDotNET/",
                     "denikson/BepInExPack_Valheim/", "Friend/ExtraMod/", "Old/DroppedMod/" })
            _http.Throttle("api/experimental/package/" + url, all);

        var r = await Service().CheckAsync(Request(p), CancellationToken.None);
        Assert.Contains(r.Errors, e => e.StartsWith("Thunderstore:") && e.Contains("429"));
        // At most the first Parallel packages used up their retries; the rest were not requested at all.
        Assert.InRange(_http.Calls - 1, UpdateCheckService.MaxRetries + 1, UpdateCheckService.Parallel * (UpdateCheckService.MaxRetries + 1));
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, (HttpStatusCode, string)> _routes = new();
        private int _calls, _indexCalls;
        /// <summary>Per-package and release API calls (the community index download is counted in <see cref="IndexCalls"/>).</summary>
        public int Calls => _calls;
        public int IndexCalls => _indexCalls;
        public bool FailAll { get; set; }

        private readonly Dictionary<string, Queue<(HttpStatusCode Code, TimeSpan? RetryAfter)>> _scripted = new();
        private int _inFlight, _maxInFlight;
        /// <summary>Most requests that were in flight at the same time.</summary>
        public int MaxInFlight => _maxInFlight;
        /// <summary>Delays each response so overlapping requests become visible.</summary>
        public TimeSpan Latency { get; set; }

        public void Respond(string urlSuffix, string body) => _routes[urlSuffix] = (HttpStatusCode.OK, body);
        public void Respond(string urlSuffix, HttpStatusCode code, string body) => _routes[urlSuffix] = (code, body);
        /// <summary>The next calls to the url answer these statuses first, then the normal route.</summary>
        public void Throttle(string urlSuffix, params (HttpStatusCode, TimeSpan?)[] first) => _scripted[urlSuffix] = new(first);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            Interlocked.Increment(ref url.Contains("/c/valheim/api/v1/package/") ? ref _indexCalls : ref _calls);
            if (FailAll) throw new HttpRequestException("No such host is known.");
            return SendSlowAsync(url, ct);
        }

        private async Task<HttpResponseMessage> SendSlowAsync(string url, CancellationToken ct)
        {
            var now = Interlocked.Increment(ref _inFlight);
            lock (_routes) _maxInFlight = Math.Max(_maxInFlight, now);
            try
            {
                if (Latency > TimeSpan.Zero) await Task.Delay(Latency, ct);
                lock (_scripted)
                {
                    var q = _scripted.FirstOrDefault(r => url.EndsWith(r.Key, StringComparison.Ordinal)).Value;
                    if (q is { Count: > 0 })
                    {
                        var (sc, ra) = q.Dequeue();
                        var resp = new HttpResponseMessage(sc) { Content = new StringContent("{}") };
                        if (ra != null) resp.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(ra.Value);
                        return resp;
                    }
                }
                var hit = _routes.FirstOrDefault(r => url.EndsWith(r.Key, StringComparison.Ordinal));
                var (code, body) = hit.Key == null ? (HttpStatusCode.NotFound, "{}") : hit.Value;
                return new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }
    }
}

public class ShortcutAndProfileArgTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void ShortcutArguments_OpenTheLauncherWithTheProfile_NotPlay()
    {
        Assert.Equal("--profile \"Surability\"", LauncherService.ShortcutArguments("Surability"));
        Assert.Equal("--profile \"Surability Admin\"", LauncherService.ShortcutArguments("Surability Admin"));
        Assert.Equal("Main Surability.lnk", LauncherService.ShortcutFileName("Surability"));
    }

    [Fact]
    public void CreateDesktopShortcut_PassesProfileArgs_AndHonoursFolder()
    {
        var platform = new RecordingPlatform(_tmp.Combine("Desktop"));
        var svc = new LauncherService(new DataPaths(_tmp.Combine("data")), new LauncherSettings(), platform);
        var exe = _tmp.Combine("app", "SurabilityLauncher.exe");

        var lnk = svc.CreateDesktopShortcut("Surability", exe);
        var custom = svc.CreateDesktopShortcut("Surability", exe, _tmp.Combine("scratch"));

        Assert.Equal(_tmp.Combine("Desktop", "Main Surability.lnk"), lnk);
        Assert.Equal(_tmp.Combine("scratch", "Main Surability.lnk"), custom);
        var (_, target, args, workDir, _, desc) = platform.Shortcuts[0];
        Assert.Equal(exe, target);
        Assert.Equal("--profile \"Surability\"", args);
        Assert.DoesNotContain("--play", args);
        Assert.Equal(_tmp.Combine("app"), workDir);
        Assert.Contains("cek update", desc);
    }

    [Fact]
    public void ProfileAlone_OpensGuiWithThatProfile()
    {
        var a = CliArgs.Parse(new[] { "--profile", "Surability" });
        Assert.False(a.IsHeadless);
        Assert.Null(a.Command);
        Assert.Null(a.PlayProfile);
        Assert.Equal("Surability", a.GuiProfile);
    }

    [Fact]
    public void ProfileWithSpaces_KeepsWholeName()
    {
        // Windows hands the quoted shortcut argument over as one argv element.
        Assert.Equal("Surability Admin", CliArgs.Parse(new[] { "--profile", "Surability Admin" }).GuiProfile);
    }

    [Fact]
    public void ProfileAsModifier_ForHeadlessCommand_IsNotAGuiProfile()
    {
        var a = CliArgs.Parse(new[] { "--install", "x.zip", "--profile", "P" });
        Assert.True(a.IsHeadless);
        Assert.Equal("P", a.Profile);
        Assert.Null(a.GuiProfile);
    }

    [Fact]
    public void Play_StaysAvailable()
    {
        var a = CliArgs.Parse(new[] { "--play", "Surability" });
        Assert.Equal("Surability", a.PlayProfile);
        Assert.Null(a.GuiProfile);
        Assert.Equal(AppInfo.DefaultProfileName, CliArgs.Parse(new[] { "--play" }).PlayProfile);
    }

    [Fact]
    public void ProfileWithoutValue_IsIgnored()
    {
        Assert.Null(CliArgs.Parse(new[] { "--profile" }).GuiProfile);
    }

    [Fact]
    public void CreateShortcut_TakesDir()
    {
        var a = CliArgs.Parse(new[] { "--create-shortcut", "Surability", "--dir", @"C:\tmp\sc" });
        Assert.Equal("--create-shortcut", a.Command);
        Assert.Equal(new[] { "Surability" }, a.Values);
        Assert.Equal(@"C:\tmp\sc", a.Dir);
    }

    [Fact]
    public void Help_DocumentsProfileAndPlay()
    {
        Assert.Contains("--profile <profil>", CliArgs.Help);
        Assert.Contains("--play [profil]", CliArgs.Help);
        Assert.Contains("--check-updates", CliArgs.Help);
    }

    private sealed class RecordingPlatform : IPlatform
    {
        public RecordingPlatform(string desktop) => DesktopDir = desktop;
        public List<(string Lnk, string Target, string Args, string WorkDir, string? Icon, string Desc)> Shortcuts { get; } = new();
        public string? FindSteamPath() => null;
        public string? FindSteamExe() => null;
        public string SteamExeName => "steam.exe";
        public bool IsProcessRunning(string processName) => false;
        public void StartProcess(string exe, IReadOnlyList<string> args, string? workingDir = null) { }
        public void OpenPath(string path) { }
        public string DesktopDir { get; }
        public void CreateShortcut(string shortcutPath, string target, string arguments, string workingDir, string? iconPath, string description) =>
            Shortcuts.Add((shortcutPath, target, arguments, workingDir, iconPath, description));
        public ICredentialStore Credentials => throw new NotSupportedException();
        public bool SupportsDirectLaunch => false;
        public bool IsSteamReady() => false;
        public DirectLaunchResult StartGameWithDoorstop(string exePath, IReadOnlyList<string> args, string workingDir,
            IReadOnlyDictionary<string, string> env, string doorstopDll) => throw new NotSupportedException();
        public string? RunAndCapture(string exe, string args, TimeSpan timeout) => null;
    }
}
