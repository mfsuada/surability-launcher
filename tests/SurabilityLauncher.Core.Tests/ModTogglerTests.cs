using SurabilityLauncher.Core.Install;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Tests.Support;
using Xunit;

namespace SurabilityLauncher.Core.Tests;

public class ModTogglerTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Disable_RenamesEveryFileToOld_IncludingNested()
    {
        var p = ZipBuilder.NewProfile(_tmp);
        _tmp.WriteBytes("profiles/p/BepInEx/plugins/M/M.dll", new byte[] { 1 });
        _tmp.WriteBytes("profiles/p/BepInEx/plugins/M/sub/a.json", new byte[] { 2 });
        var e = new ModEntry { Id = "M", Kind = ModKind.Plugin, Folders = { "BepInEx/plugins/M" } };

        var n = ModToggler.SetEnabled(p, e, false);

        Assert.Equal(2, n);
        Assert.False(e.Enabled);
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "M", "M.dll.old")));
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "M", "sub", "a.json.old")));
        Assert.False(File.Exists(Path.Combine(p.PluginsDir, "M", "M.dll")));
    }

    [Fact]
    public void Enable_ReversesDisable_AndPreservesContent()
    {
        var p = ZipBuilder.NewProfile(_tmp);
        _tmp.WriteBytes("profiles/p/BepInEx/plugins/M/M.dll", new byte[] { 1, 2, 3 });
        var e = new ModEntry { Id = "M", Kind = ModKind.Plugin, Folders = { "BepInEx/plugins/M" } };
        ModToggler.SetEnabled(p, e, false);

        var n = ModToggler.SetEnabled(p, e, true);

        Assert.Equal(1, n);
        Assert.True(e.Enabled);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(p.PluginsDir, "M", "M.dll")));
        Assert.False(File.Exists(Path.Combine(p.PluginsDir, "M", "M.dll.old")));
    }

    [Fact]
    public void Disable_Twice_DoesNotDoubleSuffix()
    {
        var p = ZipBuilder.NewProfile(_tmp);
        _tmp.Write("profiles/p/BepInEx/plugins/M/M.dll", "d");
        var e = new ModEntry { Id = "M", Kind = ModKind.Plugin, Folders = { "BepInEx/plugins/M" } };
        ModToggler.SetEnabled(p, e, false);
        Assert.Equal(0, ModToggler.SetEnabled(p, e, false));
        Assert.False(File.Exists(Path.Combine(p.PluginsDir, "M", "M.dll.old.old")));
    }

    [Fact]
    public void Enable_WhenFreshCopyExists_DeletesOldAndKeepsFresh()
    {
        var p = ZipBuilder.NewProfile(_tmp);
        _tmp.Write("profiles/p/BepInEx/plugins/M/M.dll", "fresh");
        _tmp.Write("profiles/p/BepInEx/plugins/M/M.dll.old", "stale");
        var e = new ModEntry { Id = "M", Kind = ModKind.Plugin, Folders = { "BepInEx/plugins/M" }, Enabled = false };
        ModToggler.SetEnabled(p, e, true);
        Assert.Equal("fresh", File.ReadAllText(Path.Combine(p.PluginsDir, "M", "M.dll")));
        Assert.False(File.Exists(Path.Combine(p.PluginsDir, "M", "M.dll.old")));
    }

    [Fact]
    public void SetEnabled_MissingFolder_IsIgnoredButFlagStillUpdated()
    {
        var p = ZipBuilder.NewProfile(_tmp);
        var e = new ModEntry { Id = "M", Kind = ModKind.Plugin, Folders = { "BepInEx/plugins/Nope" } };
        Assert.Equal(0, ModToggler.SetEnabled(p, e, false));
        Assert.False(e.Enabled);
    }

    [Fact]
    public void SetEnabled_BepInExPack_Throws()
    {
        var p = ZipBuilder.NewProfile(_tmp);
        Assert.Throws<InvalidOperationException>(() => ModToggler.SetEnabled(p, new ModEntry { Kind = ModKind.BepInEx }, false));
    }

    [Fact]
    public void SetEnabled_AffectsAllOwnedFolders()
    {
        var p = ZipBuilder.NewProfile(_tmp);
        _tmp.Write("profiles/p/BepInEx/plugins/A-B/x.dll", "1");
        _tmp.Write("profiles/p/BepInEx/patchers/A-B/y.dll", "2");
        var e = new ModEntry { Id = "A-B", Kind = ModKind.Package, Folders = { "BepInEx/plugins/A-B", "BepInEx/patchers/A-B" } };
        Assert.Equal(2, ModToggler.SetEnabled(p, e, false));
        Assert.True(File.Exists(Path.Combine(p.PatchersDir, "A-B", "y.dll.old")));
    }

    [Fact]
    public void LooksDisabled_TrueOnlyWhenAllFilesHaveOldSuffix()
    {
        var d = _tmp.Combine("d");
        Directory.CreateDirectory(d);
        Assert.False(ModToggler.LooksDisabled(d)); // empty
        Assert.False(ModToggler.LooksDisabled(_tmp.Combine("missing")));
        _tmp.Write("d/a.dll.old", "x");
        _tmp.Write("d/sub/b.OLD", "x");
        Assert.True(ModToggler.LooksDisabled(d));
        _tmp.Write("d/c.dll", "x");
        Assert.False(ModToggler.LooksDisabled(d));
    }
}
