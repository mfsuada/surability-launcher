using System.Text;
using SurabilityLauncher.Core.Install;
using SurabilityLauncher.Core.Logs;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Tests.Support;
using SurabilityLauncher.Core.Util;
using Xunit;

namespace SurabilityLauncher.Core.Tests;

public class SyncManifestParseTests
{
    private static readonly string Sha = new('a', 64);

    private static string Json(string plugins = "[]", string configs = "[]", int schema = 1) =>
        $"{{\"schemaVersion\":{schema},\"revision\":2,\"plugins\":{plugins},\"configs\":{configs}}}";

    [Fact]
    public void Parse_ValidManifest_RoundTrips()
    {
        var m = SyncManifest.Parse(Json($"[{{\"name\":\"P\",\"version\":\"1.0.0\",\"url\":\"u\",\"sha256\":\"{Sha}\"}}]", $"[{{\"file\":\"a.cfg\",\"mode\":\"default\",\"url\":\"u\",\"sha256\":\"{Sha}\"}}]"));
        Assert.Equal(2, m.Revision);
        Assert.Equal("P", Assert.Single(m.Plugins).Name);
        Assert.False(Assert.Single(m.Configs).IsForce);
        var again = SyncManifest.Parse(m.ToJson());
        Assert.Equal(m.Plugins[0].Sha256, again.Plugins[0].Sha256);
    }

    [Fact]
    public void Parse_PluginWithoutValidSha_IsRejected() =>
        Assert.Throws<InvalidDataException>(() => SyncManifest.Parse(Json("[{\"name\":\"P\",\"version\":\"1.0.0\",\"url\":\"u\",\"sha256\":\"\"}]")));

    [Fact]
    public void Parse_ConfigWithShortSha_IsRejected() =>
        Assert.Throws<InvalidDataException>(() => SyncManifest.Parse(Json(configs: "[{\"file\":\"a.cfg\",\"url\":\"u\",\"sha256\":\"abc\"}]")));

    [Fact]
    public void Parse_NewerSchema_IsRejected() => Assert.Throws<InvalidDataException>(() => SyncManifest.Parse(Json(schema: 2)));

    [Fact]
    public void Parse_RawControlCharsInNotes_AreTolerated()
    {
        var m = SyncManifest.Parse("{\"schemaVersion\":1,\"notes\":\"a\nb\"}");
        Assert.Equal("a\nb", m.Notes);
    }
}

public class ModsStateTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void SaveThenLoad_RoundTripsEntriesAndConfigs_CaseInsensitively()
    {
        var f = _tmp.Combine("mods.json");
        var s = new ModsState { SyncedRevision = 5 };
        s.Upsert(new ModEntry { Id = "A-B", Version = "1.0.0", Kind = ModKind.Package, Source = ModSource.Manifest, Folders = { "BepInEx/plugins/A-B" } });
        s.Config("X.cfg").BackedUp = true;
        s.Save(f);
        var l = ModsState.Load(f);
        Assert.Equal(5, l.SyncedRevision);
        Assert.Equal("1.0.0", l.Find("a-b")!.Version);
        Assert.Equal(ModSource.Manifest, l.Find("A-B")!.Source);
        Assert.True(l.Configs["x.cfg"].BackedUp);
    }

    [Fact]
    public void Load_MissingFile_ReturnsEmptyState() => Assert.Empty(ModsState.Load(_tmp.Combine("nope.json")).Mods);

    [Fact]
    public void Load_CorruptFile_IsMovedAsideAndEmptyStateReturned()
    {
        var f = _tmp.Write("mods.json", "{ this is not json");
        var s = ModsState.Load(f);
        Assert.Empty(s.Mods);
        Assert.False(File.Exists(f));
        var bak = Assert.Single(Directory.GetFiles(_tmp.Path, "mods.json.corrupt-*"));
        Assert.Equal("{ this is not json", File.ReadAllText(bak));
    }

    [Fact]
    public void Upsert_ReplacesExistingEntryIgnoringCase_AndRemoveReportsResult()
    {
        var s = new ModsState();
        s.Upsert(new ModEntry { Id = "A-B", Version = "1" });
        s.Upsert(new ModEntry { Id = "a-b", Version = "2" });
        Assert.Equal("2", Assert.Single(s.Mods).Version);
        Assert.True(s.Remove("A-B"));
        Assert.False(s.Remove("A-B"));
    }
}

public class InstallerHardeningTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void InstallThunderstoreZip_UnsafeEntry_ThrowsBeforeDeletingExistingInstall()
    {
        var p = ZipBuilder.NewProfile(_tmp);
        var keep = _tmp.Write("profiles/p/BepInEx/plugins/Auth-Name/keep.dll", "precious");
        var zip = ZipBuilder.BuildFile(_tmp.Combine("evil.zip"), ("manifest.json", ZipBuilder.ManifestJson("Name", "1.0.0")),
            ("plugins/ok.dll", "x"), ("plugins/../../../../../evil.dll", "x"));
        Assert.Throws<InvalidDataException>(() => PackageInstaller.InstallThunderstoreZip(p, zip, PackageRef.Parse("Auth-Name-1.0.0"), ModSource.Thunderstore));
        Assert.Equal("precious", File.ReadAllText(keep));
        Assert.False(File.Exists(Path.Combine(p.PluginsDir, "Auth-Name", "ok.dll")));
    }

    [Fact]
    public void InstallLocalFile_UnsafeEntry_ThrowsBeforeAnyGroupIsExtracted()
    {
        var p = ZipBuilder.NewProfile(_tmp);
        var zip = ZipBuilder.BuildFile(_tmp.Combine("evil.zip"), ("manifest.json", ZipBuilder.ManifestJson("Evil", "1.0.0")),
            ("plugins/ok.dll", "x"), ("plugins/../../../../../evil.dll", "x"));
        Assert.Throws<InvalidDataException>(() => PackageInstaller.InstallLocalFile(p, zip));
        Assert.False(Directory.Exists(Path.Combine(p.PluginsDir, "Evil")));
    }

    [Fact]
    public void InstallBepInExPack_UnsafeEntry_Throws()
    {
        var p = new Profile("p", _tmp.Combine("prof"));
        var zip = _tmp.WriteBytes("pack.zip", ZipBuilder.Build(
            ("BepInExPack_Valheim/BepInEx/core/BepInEx.Preloader.dll", "x"),
            ("BepInExPack_Valheim/../../evil.dll", "x")));
        Assert.Throws<InvalidDataException>(() => PackageInstaller.InstallBepInExPack(p, zip, PackageRef.Parse("denikson-BepInExPack_Valheim-5.4.2360")));
        Assert.False(p.HasBepInEx);
    }
}

public class LogParserHardeningTests
{
    [Fact]
    public void EnabledButNotLoaded_LogWithoutAnyGuids_ReportsNothing()
    {
        var report = LogParser.Parse("[Info   :   BepInEx] Loading [A 1.0.0]\n");
        var mods = new (ModEntry, IReadOnlyCollection<string>)[] { (new ModEntry { Id = "X-Y" }, new[] { "x.y" }) };
        Assert.Empty(LogParser.EnabledButNotLoaded(report, mods));
    }

    [Fact]
    public void Parse_StackTraceAfterThirdSample_IsStillAttachedToThatSample()
    {
        var r = LogParser.Parse("[Error  :F] 1\n[Error  :F] 2\n[Error  :F] 3\n  at Deep.Frame ()\n");
        var g = Assert.Single(r.ErrorGroups);
        Assert.Equal(3, g.Count);
        Assert.Contains("at Deep.Frame", g.Samples[2]);
    }
}

public class HttpFileFetcherTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    public async Task FetchAsync_InvalidExpectedSha_IsRejectedWithoutNetwork(string sha) =>
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new HttpFileFetcher().FetchAsync("https://invalid.invalid/x.zip", sha, _tmp.Combine("c.zip"), null, CancellationToken.None));

    [Fact]
    public async Task FetchAsync_CachedFileWithMatchingSha_IsReturnedWithoutDownloading()
    {
        var bytes = Encoding.UTF8.GetBytes("cached");
        var cache = _tmp.WriteBytes("c.zip", bytes);
        var r = await new HttpFileFetcher().FetchAsync("https://invalid.invalid/x.zip", FileUtil.Sha256(bytes), cache, null, CancellationToken.None);
        Assert.Equal(cache, r);
    }
}
