using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Tests.Support;
using SurabilityLauncher.Core.Util;
using Xunit;

namespace SurabilityLauncher.Core.Tests;

public class SyncPlannerTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private Profile Profile() => ZipBuilder.NewProfile(_tmp);

    private static SyncManifest Manifest(int rev = 1) => new()
    {
        Revision = rev,
        Bepinex = new BepInExInfo { Package = "denikson-BepInExPack_Valheim", Version = "5.4.2360" },
        Mods = { new ManifestMod { Package = "Auth-Mod", Version = "1.0.0" } },
        Plugins = { new ManifestPlugin { Name = "MyPlugin", Version = "1.0.0", Url = "https://x/y.zip", Sha256 = "aaa" } },
        Configs = { new ManifestConfig { File = "a.cfg", Mode = "force", Url = "https://x/a.cfg", Sha256 = FileUtil.Sha256(System.Text.Encoding.UTF8.GetBytes("v1")) } },
    };

    /// <summary>Profile whose state and files match <see cref="Manifest"/> exactly.</summary>
    private (Profile, ModsState) UpToDate()
    {
        var p = Profile();
        Directory.CreateDirectory(Path.Combine(p.CoreDir));
        File.WriteAllText(p.PreloaderDll, "x");
        Directory.CreateDirectory(Path.Combine(p.PluginsDir, "Auth-Mod"));
        Directory.CreateDirectory(Path.Combine(p.PluginsDir, "MyPlugin"));
        File.WriteAllText(Path.Combine(p.ConfigDir, "a.cfg"), "v1");
        var s = new ModsState();
        s.Mods.Add(new ModEntry { Id = "denikson-BepInExPack_Valheim", Kind = ModKind.BepInEx, Version = "5.4.2360" });
        s.Mods.Add(new ModEntry { Id = "Auth-Mod", Kind = ModKind.Package, Version = "1.0.0", Folders = { "BepInEx/plugins/Auth-Mod" }, Source = ModSource.Manifest });
        s.Mods.Add(new ModEntry { Id = "MyPlugin", Kind = ModKind.Plugin, Version = "1.0.0", Sha256 = "aaa", Folders = { "BepInEx/plugins/MyPlugin" }, Source = ModSource.Manifest });
        return (p, s);
    }

    [Fact]
    public void FreshProfile_PlansBepInExModPluginAndConfig()
    {
        var plan = SyncPlanner.Plan(Manifest(), new ModsState(), Profile());
        Assert.Equal(new[]
        {
            SyncActionKind.InstallBepInEx, SyncActionKind.InstallMod, SyncActionKind.InstallPlugin, SyncActionKind.CreateConfig,
        }, plan.Actions.Select(a => a.Kind).ToArray());
        Assert.True(plan.HasChanges);
        Assert.True(plan.HasPackageChanges);
        Assert.Empty(plan.OffManifest);
    }

    [Fact]
    public void UpToDateProfile_HasNoActions()
    {
        var (p, s) = UpToDate();
        var plan = SyncPlanner.Plan(Manifest(), s, p);
        Assert.Empty(plan.Actions);
        Assert.False(plan.HasChanges);
        Assert.Equal(4, plan.UpToDate.Count);
    }

    [Fact]
    public void ModVersionDiffers_PlansUpdateMod()
    {
        var (p, s) = UpToDate();
        s.Find("Auth-Mod")!.Version = "0.9.0";
        var a = Assert.Single(SyncPlanner.Plan(Manifest(), s, p).Actions);
        Assert.Equal(SyncActionKind.UpdateMod, a.Kind);
        Assert.Equal("0.9.0", a.FromVersion);
        Assert.Equal("1.0.0", a.ToVersion);
    }

    [Fact]
    public void PluginVersionDiffers_PlansUpdatePlugin()
    {
        var (p, s) = UpToDate();
        s.Find("MyPlugin")!.Version = "0.5.0";
        Assert.Equal(SyncActionKind.UpdatePlugin, Assert.Single(SyncPlanner.Plan(Manifest(), s, p).Actions).Kind);
    }

    [Fact]
    public void PluginShaDiffersAtSameVersion_PlansUpdatePlugin()
    {
        var (p, s) = UpToDate();
        s.Find("MyPlugin")!.Sha256 = "different";
        var a = Assert.Single(SyncPlanner.Plan(Manifest(), s, p).Actions);
        Assert.Equal(SyncActionKind.UpdatePlugin, a.Kind);
        Assert.Equal(a.FromVersion, a.ToVersion);
    }

    [Fact]
    public void PluginShaComparison_IsCaseInsensitive()
    {
        var (p, s) = UpToDate();
        s.Find("MyPlugin")!.Sha256 = "AAA";
        Assert.Empty(SyncPlanner.Plan(Manifest(), s, p).Actions);
    }

    [Fact]
    public void BepInExVersionDiffers_PlansInstallBepInEx()
    {
        var (p, s) = UpToDate();
        s.BepInEx!.Version = "5.4.2200";
        Assert.Equal(SyncActionKind.InstallBepInEx, Assert.Single(SyncPlanner.Plan(Manifest(), s, p).Actions).Kind);
    }

    [Fact]
    public void BepInExStateWithoutPreloaderFile_PlansInstallBepInEx()
    {
        var (p, s) = UpToDate();
        File.Delete(p.PreloaderDll);
        Assert.Equal(SyncActionKind.InstallBepInEx, Assert.Single(SyncPlanner.Plan(Manifest(), s, p).Actions).Kind);
    }

    [Fact]
    public void DisabledManifestMod_PlansEnableMod()
    {
        var (p, s) = UpToDate();
        s.Find("Auth-Mod")!.Enabled = false;
        Assert.Equal(SyncActionKind.EnableMod, Assert.Single(SyncPlanner.Plan(Manifest(), s, p).Actions).Kind);
    }

    [Fact]
    public void DisabledManifestPlugin_PlansEnablePlugin()
    {
        var (p, s) = UpToDate();
        s.Find("MyPlugin")!.Enabled = false;
        Assert.Equal(SyncActionKind.EnablePlugin, Assert.Single(SyncPlanner.Plan(Manifest(), s, p).Actions).Kind);
    }

    [Fact]
    public void ModInStateButFolderMissing_PlansInstallMod()
    {
        var (p, s) = UpToDate();
        Directory.Delete(Path.Combine(p.PluginsDir, "Auth-Mod"));
        Assert.Equal(SyncActionKind.InstallMod, Assert.Single(SyncPlanner.Plan(Manifest(), s, p).Actions).Kind);
    }

    [Fact]
    public void ForceConfigWithDifferentContent_PlansOverwrite()
    {
        var (p, s) = UpToDate();
        File.WriteAllText(Path.Combine(p.ConfigDir, "a.cfg"), "user-edited");
        Assert.Equal(SyncActionKind.OverwriteConfig, Assert.Single(SyncPlanner.Plan(Manifest(), s, p).Actions).Kind);
    }

    [Fact]
    public void DefaultModeConfigAlreadyPresent_PlansNothing()
    {
        var (p, s) = UpToDate();
        var m = Manifest();
        m.Configs[0].Mode = "default";
        File.WriteAllText(Path.Combine(p.ConfigDir, "a.cfg"), "user-edited");
        Assert.Empty(SyncPlanner.Plan(m, s, p).Actions);
    }

    [Fact]
    public void DefaultModeConfigAbsent_PlansCreate()
    {
        var (p, s) = UpToDate();
        var m = Manifest();
        m.Configs[0].Mode = "default";
        File.Delete(Path.Combine(p.ConfigDir, "a.cfg"));
        Assert.Equal(SyncActionKind.CreateConfig, Assert.Single(SyncPlanner.Plan(m, s, p).Actions).Kind);
    }

    [Fact]
    public void ConfigOnlyChanges_DoNotCountAsPackageChanges()
    {
        var (p, s) = UpToDate();
        File.WriteAllText(Path.Combine(p.ConfigDir, "a.cfg"), "other");
        var plan = SyncPlanner.Plan(Manifest(), s, p);
        Assert.True(plan.HasChanges);
        Assert.False(plan.HasPackageChanges);
    }

    [Fact]
    public void OffManifestUserMods_AreListedButNeverInActions()
    {
        var (p, s) = UpToDate();
        s.Mods.Add(new ModEntry { Id = "User-Extra", Kind = ModKind.Package, Version = "3.0.0", Source = ModSource.Thunderstore });
        var plan = SyncPlanner.Plan(Manifest(), s, p);
        Assert.Equal("User-Extra", Assert.Single(plan.OffManifest).Id);
        Assert.DoesNotContain(plan.Actions, a => a.Id == "User-Extra");
    }

    [Fact]
    public void ManifestSourcedDependencyOfManifestMod_IsNotOffManifest()
    {
        var (p, s) = UpToDate();
        s.Find("Auth-Mod")!.Dependencies.Add("Lib-Dep-1.0.0");
        s.Mods.Add(new ModEntry { Id = "Lib-Dep", Kind = ModKind.Package, Source = ModSource.Manifest });
        Assert.Empty(SyncPlanner.Plan(Manifest(), s, p).OffManifest);
    }

    [Fact]
    public void UserInstalledDependency_StaysOffManifest()
    {
        var (p, s) = UpToDate();
        s.Find("Auth-Mod")!.Dependencies.Add("Lib-Dep-1.0.0");
        s.Mods.Add(new ModEntry { Id = "Lib-Dep", Kind = ModKind.Package, Source = ModSource.Thunderstore });
        Assert.Equal("Lib-Dep", Assert.Single(SyncPlanner.Plan(Manifest(), s, p).OffManifest).Id);
    }

    [Fact]
    public void ManifestSourcedModNobodyDependsOn_IsOffManifest()
    {
        var (p, s) = UpToDate();
        s.Mods.Add(new ModEntry { Id = "Old-Removed", Kind = ModKind.Package, Source = ModSource.Manifest });
        Assert.Equal("Old-Removed", Assert.Single(SyncPlanner.Plan(Manifest(), s, p).OffManifest).Id);
    }

    [Fact]
    public void BepInExEntry_IsNeverOffManifest()
    {
        var (_, s) = UpToDate();
        Assert.DoesNotContain(SyncPlanner.OffManifest(Manifest(), s), m => m.Kind == ModKind.BepInEx);
    }

    [Theory]
    [InlineData(5, 3, true)]
    [InlineData(3, 3, false)]
    [InlineData(2, 3, false)]
    public void RevisionAhead_ComparesManifestRevisionToSyncedRevision(int manifestRev, int synced, bool expected)
    {
        var (p, s) = UpToDate();
        s.SyncedRevision = synced;
        Assert.Equal(expected, SyncPlanner.Plan(Manifest(manifestRev), s, p).RevisionAhead);
    }

    [Fact]
    public void ModVersionComparison_IsNumericNotLexical()
    {
        var (p, s) = UpToDate();
        var m = Manifest();
        m.Mods[0].Version = "1.10.0";
        s.Find("Auth-Mod")!.Version = "1.10.0";
        Assert.Empty(SyncPlanner.Plan(m, s, p).Actions);
    }
}
