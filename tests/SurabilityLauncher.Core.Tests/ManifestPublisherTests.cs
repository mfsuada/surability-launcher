using System.IO.Compression;
using System.Text;
using SurabilityLauncher.Core.Admin;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Services;
using SurabilityLauncher.Core.Tests.Support;
using SurabilityLauncher.Core.Util;
using Xunit;

namespace SurabilityLauncher.Core.Tests;

public class ManifestPublisherTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private static SyncManifest Live() => new()
    {
        Revision = 3,
        Name = "Surability",
        Bepinex = new BepInExInfo { Package = "denikson-BepInExPack_Valheim", Version = "5.4.2360" },
        Mods = { new ManifestMod { Package = "Auth-Mod", Version = "1.0.0" } },
    };

    private static ModEntry Bep() => new() { Id = "denikson-BepInExPack_Valheim", Kind = ModKind.BepInEx, Version = "5.4.2360" };

    // ---- EffectivePublish / private ----

    [Fact]
    public void EffectivePublish_Default_PublishesOnlyItemsInLiveManifest()
    {
        var live = Live();
        live.Plugins.Add(new ManifestPlugin { Name = "InLive", Version = "1.0.0" });
        Assert.True(ManifestPublisher.EffectivePublish(new ModEntry { Id = "Auth-Mod", Kind = ModKind.Package }, live));
        Assert.True(ManifestPublisher.EffectivePublish(new ModEntry { Id = "InLive", Kind = ModKind.Plugin }, live));
        Assert.False(ManifestPublisher.EffectivePublish(new ModEntry { Id = "Other-Mod", Kind = ModKind.Package }, live));
    }

    [Fact]
    public void EffectivePublish_ExplicitFlagOverridesDefault()
    {
        var live = Live();
        Assert.True(ManifestPublisher.EffectivePublish(new ModEntry { Id = "Other-Mod", Publish = true }, live));
        Assert.False(ManifestPublisher.EffectivePublish(new ModEntry { Id = "Auth-Mod", Publish = false }, live));
    }

    [Theory]
    [InlineData("PovCannonWeapon")]
    [InlineData("PovCannonQuiver")]
    [InlineData("povcannonweapon")]
    public void EffectivePublish_AdminOnlyPlugins_NeverPublishedEvenWhenFlagged(string id) =>
        Assert.False(ManifestPublisher.EffectivePublish(new ModEntry { Id = id, Publish = true, Kind = ModKind.Plugin }, Live()));

    [Fact]
    public void EffectivePublish_AdminOnlyPlugin_AlsoExcludedWhenAlreadyInLiveManifest()
    {
        var live = Live();
        live.Plugins.Add(new ManifestPlugin { Name = "PovCannonWeapon", Version = "1.0.0" });
        Assert.False(ManifestPublisher.EffectivePublish(new ModEntry { Id = "PovCannonWeapon", Kind = ModKind.Plugin }, live));
    }

    [Fact]
    public void EffectiveConfigPublish_AndMode_FallBackToLiveManifest()
    {
        var live = Live();
        live.Configs.Add(new ManifestConfig { File = "a.cfg", Mode = "default" });
        Assert.True(ManifestPublisher.EffectiveConfigPublish("A.cfg", null, live));
        Assert.False(ManifestPublisher.EffectiveConfigPublish("b.cfg", null, live));
        Assert.False(ManifestPublisher.EffectiveConfigPublish("a.cfg", new ConfigState { Publish = false }, live));
        Assert.True(ManifestPublisher.EffectiveConfigPublish("b.cfg", new ConfigState { Publish = true }, live));
        Assert.Equal("default", ManifestPublisher.ConfigMode("a.cfg", null, live));
        Assert.Equal("force", ManifestPublisher.ConfigMode("b.cfg", null, live));
        Assert.Equal("force", ManifestPublisher.ConfigMode("a.cfg", new ConfigState { Mode = "force" }, live));
    }

    // ---- Validate ----

    [Fact]
    public void Validate_ThrowsWhenCannonPluginInPlugins()
    {
        var m = Live();
        m.Plugins.Add(new ManifestPlugin { Name = "PovCannonWeapon", Version = "1.0.0" });
        var ex = Assert.Throws<InvalidOperationException>(() => ManifestPublisher.Validate(m));
        Assert.Contains("PovCannonWeapon", ex.Message);
    }

    [Fact]
    public void Validate_ThrowsWhenCannonSneaksInAsThunderstoreMod()
    {
        var m = Live();
        m.Mods.Add(new ManifestMod { Package = "Fajar-PovCannonQuiver", Version = "1.0.0" });
        Assert.Throws<InvalidOperationException>(() => ManifestPublisher.Validate(m));
    }

    [Fact]
    public void Validate_CleanManifest_DoesNotThrow() => ManifestPublisher.Validate(Live());

    // ---- Diff ----

    [Fact]
    public void Diff_IdenticalManifests_IsEmpty()
    {
        var d = ManifestPublisher.Diff(Live(), Live());
        Assert.True(d.IsEmpty);
        Assert.Equal("tanpa perubahan isi", d.Summary());
    }

    [Fact]
    public void Diff_DetectsAddedRemovedAndChangedMods()
    {
        var live = Live();
        live.Mods.Add(new ManifestMod { Package = "Auth-Gone", Version = "1.0.0" });
        var next = Live();
        next.Mods[0].Version = "2.0.0";
        next.Mods.Add(new ManifestMod { Package = "Auth-New", Version = "0.1.0" });
        var d = ManifestPublisher.Diff(live, next);
        Assert.Equal(new[] { "Auth-New 0.1.0" }, d.AddedMods.ToArray());
        Assert.Equal(new[] { "Auth-Gone 1.0.0" }, d.RemovedMods.ToArray());
        Assert.Equal(new[] { "Auth-Mod 1.0.0 → 2.0.0" }, d.ChangedMods.ToArray());
        Assert.False(d.IsEmpty);
    }

    [Fact]
    public void Diff_PluginShaChangeAtSameVersion_IsChange()
    {
        var live = Live();
        live.Plugins.Add(new ManifestPlugin { Name = "P", Version = "1.0.0", Sha256 = "aa" });
        var next = Live();
        next.Plugins.Add(new ManifestPlugin { Name = "P", Version = "1.0.0", Sha256 = "bb" });
        var d = ManifestPublisher.Diff(live, next);
        Assert.Contains("P 1.0.0 (isi file berubah)", d.ChangedPlugins);
    }

    [Fact]
    public void Diff_PluginAddedRemovedVersionChanged()
    {
        var live = Live();
        live.Plugins.Add(new ManifestPlugin { Name = "Old", Version = "1.0.0", Sha256 = "a" });
        live.Plugins.Add(new ManifestPlugin { Name = "Chg", Version = "1.0.0", Sha256 = "a" });
        var next = Live();
        next.Plugins.Add(new ManifestPlugin { Name = "New", Version = "1.0.0", Sha256 = "a" });
        next.Plugins.Add(new ManifestPlugin { Name = "Chg", Version = "1.1.0", Sha256 = "a" });
        var d = ManifestPublisher.Diff(live, next);
        Assert.Equal(new[] { "New 1.0.0" }, d.AddedPlugins.ToArray());
        Assert.Equal(new[] { "Old 1.0.0" }, d.RemovedPlugins.ToArray());
        Assert.Equal(new[] { "Chg 1.0.0 → 1.1.0" }, d.ChangedPlugins.ToArray());
    }

    [Fact]
    public void Diff_ConfigAddedRemovedShaChangedAndModeChanged()
    {
        var live = Live();
        live.Configs.Add(new ManifestConfig { File = "sha.cfg", Mode = "force", Sha256 = "1" });
        live.Configs.Add(new ManifestConfig { File = "mode.cfg", Mode = "force", Sha256 = "1" });
        live.Configs.Add(new ManifestConfig { File = "gone.cfg", Mode = "force", Sha256 = "1" });
        var next = Live();
        next.Configs.Add(new ManifestConfig { File = "sha.cfg", Mode = "force", Sha256 = "2" });
        next.Configs.Add(new ManifestConfig { File = "mode.cfg", Mode = "default", Sha256 = "1" });
        next.Configs.Add(new ManifestConfig { File = "new.cfg", Mode = "force", Sha256 = "1" });
        var d = ManifestPublisher.Diff(live, next);
        Assert.Equal(new[] { "new.cfg (force)" }, d.AddedConfigs.ToArray());
        Assert.Equal(new[] { "gone.cfg" }, d.RemovedConfigs.ToArray());
        Assert.Contains("sha.cfg (isi berubah)", d.ChangedConfigs);
        Assert.Contains("mode.cfg (mode force → default)", d.ChangedConfigs);
    }

    [Fact]
    public void Diff_BepInExVersionChange_IsReportedAndNotEmpty()
    {
        var next = Live();
        next.Bepinex.Version = "5.4.2400";
        var d = ManifestPublisher.Diff(Live(), next);
        Assert.Equal("5.4.2360 → 5.4.2400", d.BepInExChange);
        Assert.False(d.IsEmpty);
        Assert.Contains(d.Lines(), l => l.StartsWith("~ BepInExPack"));
    }

    [Fact]
    public void Diff_BepInExPackageChange_IsReported()
    {
        var next = Live();
        next.Bepinex.Package = "other-Pack";
        Assert.NotNull(ManifestPublisher.Diff(Live(), next).BepInExChange);
    }

    // ---- Plan ----

    [Fact]
    public void Plan_CommitPathsAreChangedConfigsThenManifestLast_AssetsSorted_TagFromRevision()
    {
        var live = Live();
        live.Configs.Add(new ManifestConfig { File = "same.cfg", Sha256 = "1" });
        live.Configs.Add(new ManifestConfig { File = "chg.cfg", Sha256 = "1" });
        var next = Live();
        next.Revision = 4;
        next.Configs.Add(new ManifestConfig { File = "same.cfg", Sha256 = "1" });
        next.Configs.Add(new ManifestConfig { File = "chg.cfg", Sha256 = "2" });
        next.Configs.Add(new ManifestConfig { File = "sub/new.cfg", Sha256 = "3" });
        var cand = new PublishCandidate { Manifest = next };
        cand.PluginZips["Fajar-Zed-1.0.0.zip"] = new byte[] { 1 };
        cand.PluginZips["Fajar-Alpha-1.0.0.zip"] = new byte[] { 2 };

        var plan = ManifestPublisher.Plan(live, cand);

        Assert.Equal("manifest-r4", plan.ReleaseTag);
        Assert.Equal(new[] { "manifest/config/chg.cfg", "manifest/config/sub/new.cfg", "manifest/surability.json" }, plan.CommitPaths.ToArray());
        Assert.Equal(new[] { "Fajar-Alpha-1.0.0.zip", "Fajar-Zed-1.0.0.zip" }, plan.AssetNames.ToArray());
        Assert.StartsWith("manifest: r4", plan.CommitMessage);
        Assert.Contains("r4", plan.Describe());
    }

    [Fact]
    public void Plan_NoConfigChange_CommitsOnlyManifest()
    {
        var next = Live();
        next.Revision = 4;
        var plan = ManifestPublisher.Plan(Live(), new PublishCandidate { Manifest = next });
        Assert.Equal(new[] { "manifest/surability.json" }, plan.CommitPaths.ToArray());
        Assert.Empty(plan.AssetNames);
    }

    [Fact]
    public void Urls_UseRepoAndRevisionTag()
    {
        Assert.Equal("https://github.com/mfsuada/surability-launcher/releases/download/manifest-r5/Fajar-P-1.0.0.zip",
            ManifestPublisher.PluginUrl(5, ManifestPublisher.PluginAssetName("P", "1.0.0")));
        Assert.Equal("https://raw.githubusercontent.com/mfsuada/surability-launcher/main/manifest/config/a/b.cfg", ManifestPublisher.ConfigUrl("a/b.cfg"));
    }

    // ---- BuildPluginZip ----

    private string PluginDir(string name, string dllContent = "dll-bytes")
    {
        var dir = _tmp.Combine("profiles", "p", "BepInEx", "plugins", name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, name + ".dll"), dllContent);
        return dir;
    }

    [Fact]
    public void BuildPluginZip_IsDeterministic()
    {
        var dir = PluginDir("P");
        File.WriteAllText(Path.Combine(dir, "data.json"), "{}");
        var a = ManifestPublisher.BuildPluginZip("P", "1.0.0", dir);
        File.SetLastWriteTimeUtc(Path.Combine(dir, "P.dll"), new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc)); // file mtimes must not leak into the zip
        var b = ManifestPublisher.BuildPluginZip("P", "1.0.0", dir);
        Assert.Equal(FileUtil.Sha256(a), FileUtil.Sha256(b));
    }

    [Fact]
    public void BuildPluginZip_ChangesWhenContentOrVersionChanges()
    {
        var dir = PluginDir("P");
        var a = ManifestPublisher.BuildPluginZip("P", "1.0.0", dir);
        Assert.NotEqual(FileUtil.Sha256(a), FileUtil.Sha256(ManifestPublisher.BuildPluginZip("P", "1.0.1", dir)));
        File.WriteAllText(Path.Combine(dir, "P.dll"), "changed");
        Assert.NotEqual(FileUtil.Sha256(a), FileUtil.Sha256(ManifestPublisher.BuildPluginZip("P", "1.0.0", dir)));
    }

    [Fact]
    public void BuildPluginZip_ContainsThunderstoreLayout_StripsOldSuffix_SkipsPdb()
    {
        var dir = PluginDir("P");
        File.Move(Path.Combine(dir, "P.dll"), Path.Combine(dir, "P.dll.old")); // disabled in the admin profile
        File.WriteAllText(Path.Combine(dir, "P.pdb"), "sym");
        var bytes = ManifestPublisher.BuildPluginZip("P", "2.0.0", dir);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var names = zip.Entries.Select(e => e.FullName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "README.md", "icon.png", "manifest.json", "plugins/P/P.dll" }.OrderBy(x => x, StringComparer.Ordinal), names);
        using var r = new StreamReader(zip.GetEntry("manifest.json")!.Open());
        var manifest = r.ReadToEnd();
        Assert.Contains("\"version_number\": \"2.0.0\"", manifest);
        Assert.Contains("\"name\": \"P\"", manifest);
    }

    [Fact]
    public void BuildPluginZip_RoundTripsThroughLocalInstaller()
    {
        var dir = PluginDir("P", "payload");
        var zipPath = _tmp.WriteBytes("z/Fajar-P-1.0.0.zip", ManifestPublisher.BuildPluginZip("P", "1.0.0", dir));
        var p = ZipBuilder.NewProfile(_tmp, "other");
        var e = Assert.Single(Install.PackageInstaller.InstallLocalFile(p, zipPath));
        Assert.Equal("P", e.Id);
        Assert.Equal("1.0.0", e.Version);
        Assert.Equal("payload", File.ReadAllText(Path.Combine(p.PluginsDir, "P", "P.dll")));
    }

    // ---- BuildCandidate ----

    private (Profile, ModsState) AdminProfile(string dllContent = "dll-bytes")
    {
        var p = ZipBuilder.NewProfile(_tmp, "admin");
        var dir = Path.Combine(p.PluginsDir, "MyPlugin");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "MyPlugin.dll"), dllContent);
        var s = new ModsState();
        s.Mods.Add(Bep());
        s.Mods.Add(new ModEntry { Id = "MyPlugin", Kind = ModKind.Plugin, Version = "1.0.0", Folders = { "BepInEx/plugins/MyPlugin" } });
        return (p, s);
    }

    [Fact]
    public void BuildCandidate_ReusesLiveZipBytes_WhenInstalledFilesIdentical_SoNoPluginChange()
    {
        var (p, s) = AdminProfile();
        byte[] liveZip;
        // Make the live zip bytes differ (e.g. built by another tool/timestamp) but with identical file content.
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            var e = z.CreateEntry("plugins/MyPlugin/MyPlugin.dll", CompressionLevel.NoCompression);
            e.LastWriteTime = new DateTimeOffset(2024, 5, 5, 5, 5, 4, TimeSpan.Zero);
            using (var w = e.Open()) w.Write(Encoding.UTF8.GetBytes("dll-bytes"));
            var m = z.CreateEntry("manifest.json");
            using (var mw = m.Open()) mw.Write(Encoding.UTF8.GetBytes("{}"));
        }
        liveZip = ms.ToArray();
        var live = Live();
        live.Plugins.Add(new ManifestPlugin { Name = "MyPlugin", Version = "1.0.0", Sha256 = FileUtil.Sha256(liveZip), Url = "u" });

        var cand = ManifestPublisher.BuildCandidate(p, s, live, new Dictionary<string, byte[]> { ["MyPlugin"] = liveZip }, _ => null, Now);

        var plugin = Assert.Single(cand.Manifest.Plugins);
        Assert.Equal(FileUtil.Sha256(liveZip), plugin.Sha256);
        Assert.Equal(liveZip, cand.PluginZips["Fajar-MyPlugin-1.0.0.zip"]);
        Assert.Empty(ManifestPublisher.Diff(live, cand.Manifest).ChangedPlugins);
        Assert.Equal(4, cand.Manifest.Revision);
        Assert.EndsWith("/manifest-r4/Fajar-MyPlugin-1.0.0.zip", plugin.Url);
    }

    [Fact]
    public void BuildCandidate_BuildsNewZip_WhenInstalledFilesDiffer()
    {
        var (p, s) = AdminProfile("NEW dll bytes");
        var oldDir = Path.Combine(_tmp.Path, "old");
        Directory.CreateDirectory(oldDir);
        File.WriteAllText(Path.Combine(oldDir, "MyPlugin.dll"), "dll-bytes");
        var liveZip = ManifestPublisher.BuildPluginZip("MyPlugin", "1.0.0", oldDir);
        var live = Live();
        live.Plugins.Add(new ManifestPlugin { Name = "MyPlugin", Version = "1.0.0", Sha256 = FileUtil.Sha256(liveZip), Url = "u" });

        var cand = ManifestPublisher.BuildCandidate(p, s, live, new Dictionary<string, byte[]> { ["MyPlugin"] = liveZip }, _ => null, Now);

        var plugin = Assert.Single(cand.Manifest.Plugins);
        Assert.NotEqual(FileUtil.Sha256(liveZip), plugin.Sha256);
        var d = ManifestPublisher.Diff(live, cand.Manifest);
        Assert.Contains("MyPlugin 1.0.0 (isi file berubah)", d.ChangedPlugins);
        Assert.StartsWith("r4:", cand.Manifest.Notes);
    }

    [Fact]
    public void BuildCandidate_NewPluginNotInLive_IsPublishedOnlyWhenFlagged()
    {
        var (p, s) = AdminProfile();
        var live = Live();
        var none = ManifestPublisher.BuildCandidate(p, s, live, new Dictionary<string, byte[]>(), _ => null, Now);
        Assert.Empty(none.Manifest.Plugins);
        s.Find("MyPlugin")!.Publish = true;
        var one = ManifestPublisher.BuildCandidate(p, s, live, new Dictionary<string, byte[]>(), _ => null, Now);
        Assert.Equal("MyPlugin", Assert.Single(one.Manifest.Plugins).Name);
    }

    [Fact]
    public void BuildCandidate_PluginWithoutVersion_AsksCallback_OrSkipsWithWarning()
    {
        var (p, s) = AdminProfile();
        var e = s.Find("MyPlugin")!;
        e.Version = null;
        e.Publish = true;
        var asked = new List<string>();
        var skipped = ManifestPublisher.BuildCandidate(p, s, Live(), new Dictionary<string, byte[]>(), x => { asked.Add(x.Id); return null; }, Now);
        Assert.Equal(new[] { "MyPlugin" }, asked.ToArray());
        Assert.Empty(skipped.Manifest.Plugins);
        Assert.Contains(skipped.Warnings, w => w.Contains("MyPlugin"));
        var answered = ManifestPublisher.BuildCandidate(p, s, Live(), new Dictionary<string, byte[]>(), _ => "0.3.0", Now);
        Assert.Equal("0.3.0", Assert.Single(answered.Manifest.Plugins).Version);
    }

    [Fact]
    public void BuildCandidate_PluginFolderMissing_IsSkippedWithWarning()
    {
        var (p, s) = AdminProfile();
        s.Find("MyPlugin")!.Publish = true;
        Directory.Delete(Path.Combine(p.PluginsDir, "MyPlugin"), true);
        var c = ManifestPublisher.BuildCandidate(p, s, Live(), new Dictionary<string, byte[]>(), _ => null, Now);
        Assert.Empty(c.Manifest.Plugins);
        Assert.Contains(c.Warnings, w => w.Contains("tidak ada"));
    }

    [Fact]
    public void BuildCandidate_CannonPlugin_NeverReachesManifestEvenWithPublishTrue()
    {
        var (p, s) = AdminProfile();
        Directory.CreateDirectory(Path.Combine(p.PluginsDir, "PovCannonWeapon"));
        File.WriteAllText(Path.Combine(p.PluginsDir, "PovCannonWeapon", "x.dll"), "x");
        s.Mods.Add(new ModEntry { Id = "PovCannonWeapon", Kind = ModKind.Plugin, Version = "1.0.0", Publish = true, Folders = { "BepInEx/plugins/PovCannonWeapon" } });
        s.Mods.Add(new ModEntry { Id = "Fajar-PovCannonQuiver", Kind = ModKind.Package, Version = "1.0.0", Publish = true });
        var c = ManifestPublisher.BuildCandidate(p, s, Live(), new Dictionary<string, byte[]>(), _ => null, Now);
        Assert.DoesNotContain(c.Manifest.Plugins, x => AppInfo.IsAlwaysPrivate(x.Name));
        Assert.DoesNotContain(c.Manifest.Mods, x => AppInfo.IsAlwaysPrivate(x.Package));
        Assert.DoesNotContain(c.PluginZips.Keys, k => k.Contains("PovCannon"));
    }

    [Fact]
    public void BuildCandidate_DependencyClosure_IncludesInstalledDepsAndWarnsForUninstalledOnes()
    {
        var p = ZipBuilder.NewProfile(_tmp, "admin");
        var s = new ModsState();
        s.Mods.Add(Bep());
        s.Mods.Add(new ModEntry
        {
            Id = "Auth-Root", Kind = ModKind.Package, Version = "1.0.0", Publish = true,
            Dependencies = { "Auth-Installed-2.0.0", "Auth-Missing-3.0.0", "denikson-BepInExPack_Valheim-5.4.2202", "garbage" },
        });
        s.Mods.Add(new ModEntry { Id = "Auth-Installed", Kind = ModKind.Package, Version = "2.5.0", Dependencies = { "Auth-Deep-1.1.1" } });
        s.Mods.Add(new ModEntry { Id = "Auth-Deep", Kind = ModKind.Package, Version = "1.2.0" });
        s.Mods.Add(new ModEntry { Id = "Auth-Unrelated", Kind = ModKind.Package, Version = "1.0.0" }); // not in live, not flagged

        var c = ManifestPublisher.BuildCandidate(p, s, Live(), new Dictionary<string, byte[]>(), _ => null, Now);

        var mods = c.Manifest.Mods.ToDictionary(m => m.Package, m => m.Version);
        Assert.Equal("1.0.0", mods["Auth-Root"]);
        Assert.Equal("2.5.0", mods["Auth-Installed"]); // installed version wins over the declared one
        Assert.Equal("1.2.0", mods["Auth-Deep"]);
        Assert.Equal("3.0.0", mods["Auth-Missing"]); // falls back to the declared version
        Assert.DoesNotContain("Auth-Unrelated", mods.Keys);
        Assert.DoesNotContain(mods.Keys, k => k.Contains("BepInExPack"));
        Assert.Contains(c.Warnings, w => w.Contains("Auth-Missing"));
        // Auth-Mod from the live manifest is not installed/flagged in admin profile, so it is removed
        Assert.Contains("Auth-Mod 1.0.0", ManifestPublisher.Diff(Live(), c.Manifest).RemovedMods);
    }

    [Fact]
    public void BuildCandidate_ConfigsFollowFlagsAndLiveManifest_WithShaOfFileBytes()
    {
        var p = ZipBuilder.NewProfile(_tmp, "admin");
        File.WriteAllText(Path.Combine(p.ConfigDir, "keep.cfg"), "keep");
        File.WriteAllText(Path.Combine(p.ConfigDir, "flag.cfg"), "flag");
        File.WriteAllText(Path.Combine(p.ConfigDir, "private.cfg"), "private");
        Directory.CreateDirectory(Path.Combine(p.ConfigDir, "sub"));
        File.WriteAllText(Path.Combine(p.ConfigDir, "sub", "n.cfg"), "nested");
        var s = new ModsState();
        s.Mods.Add(Bep());
        s.Config("flag.cfg").Publish = true;
        s.Config("flag.cfg").Mode = "default";
        s.Config("sub/n.cfg").Publish = true;
        var live = Live();
        live.Configs.Add(new ManifestConfig { File = "keep.cfg", Mode = "force", Sha256 = "old" });
        live.Configs.Add(new ManifestConfig { File = "vanished.cfg", Mode = "force", Sha256 = "x" });

        var c = ManifestPublisher.BuildCandidate(p, s, live, new Dictionary<string, byte[]>(), _ => null, Now);

        Assert.Equal(new[] { "flag.cfg", "keep.cfg", "sub/n.cfg" }, c.Manifest.Configs.Select(x => x.File).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        var flag = c.Manifest.Configs.Single(x => x.File == "flag.cfg");
        Assert.Equal("default", flag.Mode);
        Assert.Equal(FileUtil.Sha256(Encoding.UTF8.GetBytes("flag")), flag.Sha256);
        Assert.Equal("keep", Encoding.UTF8.GetString(c.ConfigFiles["keep.cfg"]));
        Assert.Contains(c.Warnings, w => w.Contains("vanished.cfg"));
    }

    [Fact]
    public void BuildCandidate_BepInExFromStateOrFallsBackToLive_AndKeepsGameAndServer()
    {
        var p = ZipBuilder.NewProfile(_tmp, "admin");
        var live = Live();
        live.Game.ValheimVersion = "1.0.32";
        live.Server = new ServerInfo { Label = "S", Address = "1.2.3.4" };
        var s = new ModsState();
        var c1 = ManifestPublisher.BuildCandidate(p, s, live, new Dictionary<string, byte[]>(), _ => null, Now);
        Assert.Equal("5.4.2360", c1.Manifest.Bepinex.Version);
        Assert.Equal("1.0.32", c1.Manifest.Game.ValheimVersion);
        Assert.Equal("1.2.3.4", c1.Manifest.Server!.Address);
        s.Mods.Add(new ModEntry { Id = "denikson-BepInExPack_Valheim", Kind = ModKind.BepInEx, Version = "5.4.2400" });
        var c2 = ManifestPublisher.BuildCandidate(p, s, live, new Dictionary<string, byte[]>(), _ => null, Now);
        Assert.Equal("5.4.2400", c2.Manifest.Bepinex.Version);
        Assert.Equal("5.4.2360 → 5.4.2400", ManifestPublisher.Diff(live, c2.Manifest).BepInExChange);
    }

    // ---- ExecuteAsync ----

    private sealed class FakeGh : IGitHubClient
    {
        public List<string> Calls { get; } = new();
        public GhRelease? Existing { get; set; }
        public Dictionary<string, byte[]> Puts { get; } = new();

        public Task<string?> GetLoginAsync(CancellationToken ct) => Task.FromResult<string?>("me");
        public Task<string?> GetFileShaAsync(string path, string branch, CancellationToken ct)
        {
            Calls.Add($"sha:{path}");
            return Task.FromResult<string?>("blob-" + path);
        }
        public Task<string> PutFileAsync(string path, byte[] content, string message, string? sha, string branch, CancellationToken ct)
        {
            Calls.Add($"put:{path}");
            Puts[path] = content;
            return Task.FromResult("commit-" + path);
        }
        public Task<GhRelease?> GetReleaseByTagAsync(string tag, CancellationToken ct)
        {
            Calls.Add($"get-release:{tag}");
            return Task.FromResult(Existing);
        }
        public Task<GhRelease> CreateReleaseAsync(string tag, string name, string body, bool prerelease, string targetBranch, CancellationToken ct)
        {
            Calls.Add($"create-release:{tag}:prerelease={prerelease}");
            return Task.FromResult(new GhRelease(1, tag, "https://gh/rel/" + tag, new List<GhAsset>()));
        }
        public Task DeleteAssetAsync(long assetId, CancellationToken ct)
        {
            Calls.Add($"delete-asset:{assetId}");
            return Task.CompletedTask;
        }
        public Task UploadAssetAsync(GhRelease release, string name, byte[] data, CancellationToken ct)
        {
            Calls.Add($"upload:{name}");
            return Task.CompletedTask;
        }
    }

    private static PublishPlan SamplePlan()
    {
        var live = Live();
        var next = Live();
        next.Revision = 4;
        next.Configs.Add(new ManifestConfig { File = "a.cfg", Mode = "force", Sha256 = new string('1', 64) });
        var cand = new PublishCandidate { Manifest = next };
        cand.PluginZips["Fajar-P-1.0.0.zip"] = ZipBuilder.Build(("plugins/P/P.dll", "x"));
        cand.ConfigFiles["a.cfg"] = Encoding.UTF8.GetBytes("cfg");
        next.Plugins.Add(new ManifestPlugin { Name = "P", Version = "1.0.0", Sha256 = new string('2', 64) });
        return ManifestPublisher.Plan(live, cand);
    }

    [Fact]
    public async Task ExecuteAsync_CreatesReleaseUploadsAssetsThenPutsConfigsThenManifestLast()
    {
        var gh = new FakeGh();
        var result = await ManifestPublisher.ExecuteAsync(SamplePlan(), gh, null, CancellationToken.None);

        Assert.Equal(new[]
        {
            "get-release:manifest-r4", "create-release:manifest-r4:prerelease=True", "upload:Fajar-P-1.0.0.zip",
            "sha:manifest/config/a.cfg", "put:manifest/config/a.cfg",
            "sha:manifest/surability.json", "put:manifest/surability.json",
        }, gh.Calls.ToArray());
        Assert.Equal("commit-manifest/surability.json", result.CommitSha);
        Assert.Equal("https://gh/rel/manifest-r4", result.ReleaseUrl);
        Assert.Equal(4, result.Revision);
        Assert.Equal("cfg", Encoding.UTF8.GetString(gh.Puts["manifest/config/a.cfg"]));
        var json = Encoding.UTF8.GetString(gh.Puts["manifest/surability.json"]);
        Assert.EndsWith("\n", json);
        Assert.DoesNotContain("\r", json);
        Assert.Equal(4, SyncManifest.Parse(json).Revision);
        Assert.False(gh.Puts["manifest/surability.json"].Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF })); // no BOM
    }

    [Fact]
    public async Task ExecuteAsync_ExistingRelease_IsReused_AndExistingAssetDeletedBeforeUpload()
    {
        var gh = new FakeGh { Existing = new GhRelease(9, "manifest-r4", "https://gh/rel/existing", new List<GhAsset> { new(77, "Fajar-P-1.0.0.zip") }) };
        var result = await ManifestPublisher.ExecuteAsync(SamplePlan(), gh, null, CancellationToken.None);
        Assert.DoesNotContain(gh.Calls, c => c.StartsWith("create-release"));
        var del = gh.Calls.IndexOf("delete-asset:77");
        var up = gh.Calls.IndexOf("upload:Fajar-P-1.0.0.zip");
        Assert.True(del >= 0 && up > del);
        Assert.Equal("https://gh/rel/existing", result.ReleaseUrl);
    }

    [Fact]
    public async Task ExecuteAsync_PathOutsideManifestDir_IsRefusedBeforeAnyCall()
    {
        var plan = SamplePlan();
        plan.CommitPaths.Insert(0, ".github/workflows/ci.yml");
        var gh = new FakeGh();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ManifestPublisher.ExecuteAsync(plan, gh, null, CancellationToken.None));
        Assert.Empty(gh.Calls);
    }

    [Fact]
    public async Task ExecuteAsync_SiblingDirPrefixLikeManifestConfigEvil_IsRefused()
    {
        var plan = SamplePlan();
        plan.CommitPaths.Insert(0, "manifest/configEVIL/x.cfg");
        var gh = new FakeGh();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ManifestPublisher.ExecuteAsync(plan, gh, null, CancellationToken.None));
        Assert.Empty(gh.Calls);
    }

    [Fact]
    public async Task ExecuteAsync_ManifestWithCannonPlugin_IsRefusedBeforeAnyCall()
    {
        var plan = SamplePlan();
        plan.Candidate.Manifest.Plugins.Add(new ManifestPlugin { Name = "PovCannonQuiver", Version = "1.0.0" });
        var gh = new FakeGh();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ManifestPublisher.ExecuteAsync(plan, gh, null, CancellationToken.None));
        Assert.Empty(gh.Calls);
    }

    [Fact]
    public async Task ExecuteAsync_PluginZipContainingCannonFile_IsRefusedBeforeAnyCall()
    {
        var plan = SamplePlan();
        plan.Candidate.PluginZips["Fajar-P-1.0.0.zip"] = ZipBuilder.Build(("plugins/P/P.dll", "x"), ("plugins/P/PovCannonWeapon.dll", "secret"));
        var gh = new FakeGh();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ManifestPublisher.ExecuteAsync(plan, gh, null, CancellationToken.None));
        Assert.Contains("PovCannonWeapon", ex.Message);
        Assert.Empty(gh.Calls);
    }

    [Theory]
    [InlineData("manifest/config/../../.github/x.yml")]
    [InlineData("manifest/config//x.cfg")]
    [InlineData("manifest\\config/x.cfg")]
    [InlineData("/manifest/surability.json")]
    public async Task ExecuteAsync_TraversalStyleCommitPaths_AreRefused(string path)
    {
        var plan = SamplePlan();
        plan.CommitPaths.Insert(0, path);
        var gh = new FakeGh();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ManifestPublisher.ExecuteAsync(plan, gh, null, CancellationToken.None));
        Assert.Empty(gh.Calls);
    }

    [Fact]
    public void Validate_Manifest_ThrowsWhenCannonConfigFileListed()
    {
        var m = Live();
        m.Configs.Add(new ManifestConfig { File = "PovCannonWeapon.cfg", Sha256 = "1" });
        Assert.Throws<InvalidOperationException>(() => ManifestPublisher.Validate(m));
    }

    [Fact]
    public void BuildCandidate_CannonConfigFlaggedPublish_IsSkippedWithWarning()
    {
        var p = ZipBuilder.NewProfile(_tmp, "admin");
        File.WriteAllText(Path.Combine(p.ConfigDir, "PovCannonWeapon.cfg"), "secret");
        var s = new ModsState();
        s.Mods.Add(Bep());
        s.Config("PovCannonWeapon.cfg").Publish = true;
        var c = ManifestPublisher.BuildCandidate(p, s, Live(), new Dictionary<string, byte[]>(), _ => null, Now);
        Assert.Empty(c.Manifest.Configs);
        Assert.Empty(c.ConfigFiles);
        Assert.Contains(c.Warnings, w => w.Contains("PovCannonWeapon.cfg"));
    }

    [Fact]
    public void BuildCandidate_PackageWithoutVersion_IsSkippedWithWarning_NotPublishedAsEmptyVersion()
    {
        var p = ZipBuilder.NewProfile(_tmp, "admin");
        var s = new ModsState();
        s.Mods.Add(Bep());
        s.Mods.Add(new ModEntry { Id = "Auth-NoVer", Kind = ModKind.Package, Version = null, Publish = true });
        var c = ManifestPublisher.BuildCandidate(p, s, Live(), new Dictionary<string, byte[]>(), _ => null, Now);
        Assert.DoesNotContain(c.Manifest.Mods, x => x.Package == "Auth-NoVer");
        Assert.Contains(c.Warnings, w => w.Contains("Auth-NoVer"));
    }

    [Fact]
    public void ValidateCandidate_CleanPluginZips_DoNotThrow()
    {
        var c = new PublishCandidate { Manifest = Live() };
        c.PluginZips["Fajar-P-1.0.0.zip"] = ZipBuilder.Build(("plugins/P/P.dll", "x"));
        ManifestPublisher.Validate(c);
    }
}

public class PendingPublishAndWarningsTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private static SyncManifest Live() => new()
    {
        Revision = 5,
        Name = "Surability",
        Bepinex = new BepInExInfo { Package = "denikson-BepInExPack_Valheim", Version = "5.4.2360" },
        Mods =
        {
            new ManifestMod { Package = "treextr-PathOfValheiman", Version = "7.6.3" },
            new ManifestMod { Package = "VladasZ-Railroads", Version = "0.5.12" },
        },
        Plugins = { new ManifestPlugin { Name = "PovEpicRings", Version = "1.0.0" } },
    };

    private static ModsState State(string pov = "7.6.3", string rail = "0.5.12", string rings = "1.0.0")
    {
        var s = new ModsState();
        s.Mods.Add(new ModEntry { Id = "denikson-BepInExPack_Valheim", Kind = ModKind.BepInEx, Version = "5.4.2360", Source = ModSource.Manifest });
        s.Mods.Add(new ModEntry { Id = "treextr-PathOfValheiman", Kind = ModKind.Package, Version = pov, Source = ModSource.Manifest });
        s.Mods.Add(new ModEntry { Id = "VladasZ-Railroads", Kind = ModKind.Package, Version = rail, Source = ModSource.Manifest });
        s.Mods.Add(new ModEntry { Id = "PovEpicRings", Kind = ModKind.Plugin, Version = rings, Source = ModSource.Manifest });
        s.Mods.Add(new ModEntry { Id = "Extra-Mod", Kind = ModKind.Package, Version = "9.0.0", Source = ModSource.Thunderstore });
        return s;
    }

    [Fact]
    public void PendingVersionChanges_InSync_IsEmpty() => Assert.Empty(ManifestPublisher.PendingVersionChanges(State(), Live()));

    [Fact]
    public void PendingVersionChanges_LocalUpdates_AreListedWithBelumDipublishText()
    {
        var pending = ManifestPublisher.PendingVersionChanges(State(pov: "7.6.6", rail: "0.6.2", rings: "1.1.0"), Live());
        Assert.Equal(new[] { "PovEpicRings", "treextr-PathOfValheiman", "VladasZ-Railroads" }, pending.Select(c => c.Id).ToArray());
        Assert.Equal("versi lokal 7.6.6, manifest 7.6.3 — belum dipublish", pending.Single(c => c.Id == "treextr-PathOfValheiman").Describe());
    }

    [Fact]
    public void PendingVersionChanges_IgnoresPrivateFlaggedAndOffManifestAndMissing()
    {
        var s = State(pov: "7.6.6", rail: "0.6.2");
        s.Find("VladasZ-Railroads")!.Publish = false; // admin keeps it private: not part of the next publish
        s.Mods.RemoveAll(m => m.Id == "PovEpicRings");
        var pending = ManifestPublisher.PendingVersionChanges(s, Live());
        Assert.Equal("treextr-PathOfValheiman", Assert.Single(pending).Id);
    }

    [Fact]
    public void PendingVersionChanges_MatchWhatBuildCandidatePublishes()
    {
        var profile = ZipBuilder.NewProfile(_tmp, "Admin");
        var s = State(pov: "7.6.6");
        s.Mods.RemoveAll(m => m.Kind == ModKind.Plugin);
        var live = Live();
        live.Plugins.Clear();
        var candidate = ManifestPublisher.BuildCandidate(profile, s, live, new Dictionary<string, byte[]>(), _ => null, DateTimeOffset.Now);
        var plan = ManifestPublisher.Plan(live, candidate);
        Assert.Equal(new[] { "treextr-PathOfValheiman 7.6.3 → 7.6.6" }, plan.Diff.ChangedMods);
        Assert.Single(ManifestPublisher.PendingVersionChanges(s, live));
    }

    private PublishPlan PlanFor(ModsState s)
    {
        var profile = ZipBuilder.NewProfile(_tmp, "Admin" + Guid.NewGuid().ToString("N")[..6]);
        var live = Live();
        live.Plugins.Clear();
        s.Mods.RemoveAll(m => m.Kind == ModKind.Plugin);
        return ManifestPublisher.Plan(live, ManifestPublisher.BuildCandidate(profile, s, live, new Dictionary<string, byte[]>(), _ => null, DateTimeOffset.Now));
    }

    [Fact]
    public void ConfirmationWarnings_EmptyDiff_AddsEmptyRevisionWarning()
    {
        var plan = PlanFor(State());
        Assert.True(plan.Diff.IsEmpty);
        Assert.Equal(new[] { ManifestPublisher.ServerWarning, ManifestPublisher.EmptyDiffWarning }, ManifestPublisher.ConfirmationWarnings(plan));
        Assert.Equal("Tidak ada perubahan isi — yakin publish revisi kosong?", ManifestPublisher.EmptyDiffWarning);
    }

    [Fact]
    public void ConfirmationWarnings_RealChange_OnlyServerWarning()
    {
        var plan = PlanFor(State(pov: "7.6.6"));
        Assert.False(plan.Diff.IsEmpty);
        Assert.Equal(new[] { ManifestPublisher.ServerWarning }, ManifestPublisher.ConfirmationWarnings(plan));
        Assert.Contains("ditolak server", ManifestPublisher.ServerWarning);
    }

    [Fact]
    public async Task DryRunClient_ExecutesWholePublish_WithoutAnyWriteReachingGitHub()
    {
        var plan = PlanFor(State(pov: "7.6.6"));
        var dry = new DryRunGitHubClient();
        var result = await ManifestPublisher.ExecuteAsync(plan, dry, null, CancellationToken.None);
        Assert.Equal(6, result.Revision);
        Assert.Contains(dry.Calls, c => c.StartsWith("(skipped) PUT manifest/surability.json"));
        Assert.Contains(dry.Calls, c => c.StartsWith("(skipped) POST release manifest-r6"));
        // The type has no HttpClient (or any field that could hold one): it cannot send a request at all.
        Assert.DoesNotContain(typeof(DryRunGitHubClient).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public),
            f => typeof(HttpClient).IsAssignableFrom(f.FieldType) || typeof(HttpMessageHandler).IsAssignableFrom(f.FieldType));
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void DryRun_EnvVar(string? value, bool expected) =>
        Assert.Equal(expected, DryRunGitHubClient.IsEnabled(n => n == DryRunGitHubClient.EnvVar ? value : null));
}

public class AdminManifestModUpdateTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    [Fact]
    public async Task InstallFromThunderstore_UpdatingManifestMod_KeepsManifestSource_NewDepIsPendingAsNew()
    {
        var paths = new DataPaths(_tmp.Combine("data"));
        paths.EnsureCreated();
        var svc = new LauncherService(paths, new LauncherSettings(), new SurabilityLauncher.Core.Platform.GenericPlatform());
        // Zips pre-seeded in the download cache: no network.
        ZipBuilder.BuildFile(Path.Combine(paths.ThunderstoreCacheDir, "treextr-PathOfValheiman-7.6.6.zip"),
            ("manifest.json", ZipBuilder.ManifestJson("PathOfValheiman", "7.6.6", "New-Dep-1.0.0")), ("plugins/PoV.dll", "pov"));
        ZipBuilder.BuildFile(Path.Combine(paths.ThunderstoreCacheDir, "New-Dep-1.0.0.zip"),
            ("manifest.json", ZipBuilder.ManifestJson("Dep", "1.0.0")), ("plugins/Dep.dll", "dep"));
        var profile = svc.Profiles.Get("Admin");
        profile.EnsureCreated();
        var st = new ModsState();
        st.Mods.Add(new ModEntry { Id = "treextr-PathOfValheiman", Kind = ModKind.Package, Version = "7.6.3", Source = ModSource.Manifest });
        profile.SaveState(st);

        // Pin the dependency to the version it declares instead of asking Thunderstore for its latest.
        var entry = await svc.InstallFromThunderstoreAsync(profile, new PackageRef("treextr", "PathOfValheiman", "7.6.6"), null, CancellationToken.None,
            dependencyVersion: d => d.Version);

        Assert.Equal(ModSource.Manifest, entry.Source);
        var after = profile.LoadState();
        Assert.Equal(ModSource.Manifest, after.Find("New-Dep")!.Source);
        var live = new SyncManifest
        {
            Revision = 5,
            Bepinex = new BepInExInfo { Package = "denikson-BepInExPack_Valheim", Version = "5.4.2360" },
            Mods = { new ManifestMod { Package = "treextr-PathOfValheiman", Version = "7.6.3" } },
        };
        var pending = ManifestPublisher.PendingVersionChanges(after, live);
        Assert.Equal(new[] { ("New-Dep", true), ("treextr-PathOfValheiman", false) }, pending.Select(c => (c.Id, c.IsNew)).ToArray());
        Assert.Equal("dependensi baru 1.0.0 — belum dipublish", pending[0].Describe());
    }

    [Fact]
    public void PendingVersionChanges_AdminBehindManifest_IsNotPending()
    {
        var s = new ModsState();
        s.Mods.Add(new ModEntry { Id = "treextr-PathOfValheiman", Kind = ModKind.Package, Version = "7.5.7", Source = ModSource.Manifest });
        var live = new SyncManifest { Mods = { new ManifestMod { Package = "treextr-PathOfValheiman", Version = "7.6.3" } } };
        Assert.Empty(ManifestPublisher.PendingVersionChanges(s, live));
    }

    [Fact]
    public void SyncPlan_NeedsSync_AdminIgnoresAheadVersions_WithoutAheadDropsDowngrades()
    {
        var plan = new SyncPlan { ManifestRevision = 5, SyncedRevision = 5 };
        plan.Actions.Add(new SyncAction(SyncActionKind.UpdateMod, "treextr-PathOfValheiman", "7.6.6", "7.6.3"));
        Assert.True(plan.NeedsSync(admin: false));
        Assert.False(plan.NeedsSync(admin: true));
        plan.Actions.Add(new SyncAction(SyncActionKind.InstallMod, "New-Mod", null, "1.0.0"));
        Assert.True(plan.NeedsSync(admin: true));
        Assert.Equal(new[] { "New-Mod" }, plan.WithoutAheadOfManifest().Actions.Select(a => a.Id).ToArray());
    }
}

public class SyncPlanAheadTests
{
    [Theory]
    [InlineData(SyncActionKind.UpdateMod, "7.6.6", "7.6.3", true)]
    [InlineData(SyncActionKind.UpdateMod, "7.5.7", "7.6.3", false)]
    [InlineData(SyncActionKind.UpdatePlugin, "1.1.0", "1.0.0", true)]
    [InlineData(SyncActionKind.InstallMod, "7.6.6", "7.6.3", false)]
    public void IsAheadOfManifest(SyncActionKind kind, string from, string to, bool expected) =>
        Assert.Equal(expected, SyncPlan.IsAheadOfManifest(new SyncAction(kind, "x", from, to)));
}
