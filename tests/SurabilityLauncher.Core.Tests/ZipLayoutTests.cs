using System.IO.Compression;
using SurabilityLauncher.Core.Install;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Tests.Support;
using Xunit;

namespace SurabilityLauncher.Core.Tests;

public class ZipLayoutTests
{
    private static string[] Targets(IEnumerable<InstallTarget> t) => t.Select(x => x.Target).OrderBy(x => x, StringComparer.Ordinal).ToArray();

    [Fact]
    public void DetectLocal_OwnPluginZip_FlattensPluginsNameLevel()
    {
        // Friend-kit format: plugins/PovEpicRings/PovEpicRings.dll must become BepInEx/plugins/PovEpicRings/PovEpicRings.dll.
        var l = ZipLayout.DetectLocal(new[] { "manifest.json", "icon.png", "README.md", "plugins/PovEpicRings/PovEpicRings.dll" }, "Fajar-PovEpicRings-1.0.0", "PovEpicRings");
        var g = Assert.Single(l.Groups);
        Assert.Equal(new[] { "BepInEx/plugins/PovEpicRings/PovEpicRings.dll" }, Targets(g.Files));
    }

    [Fact]
    public void DetectLocal_PluginSubfolderWithOtherName_IsKept()
    {
        var l = ZipLayout.DetectLocal(new[] { "manifest.json", "plugins/Assets/a.bundle", "plugins/PovEpicRings/PovEpicRings.dll" }, "stem", "PovEpicRings");
        Assert.Equal(new[] { "BepInEx/plugins/PovEpicRings/Assets/a.bundle", "BepInEx/plugins/PovEpicRings/PovEpicRings/PovEpicRings.dll" }, Targets(Assert.Single(l.Groups).Files));
    }

    // ---- MapThunderstore ----

    [Fact]
    public void MapThunderstore_PluginsGoToPerPackageFolder_ConfigIsFlat_PatchersPerPackage()
    {
        var t = ZipLayout.MapThunderstore(new[]
        {
            "plugins/X/X.dll", "plugins/Y.dll", "config/a.cfg", "config/sub/b.cfg", "patchers/P/p.dll", "core/c.dll", "monomod/m.mm.dll",
        }, "Auth-Name", keepMeta: true);
        Assert.Equal(new[]
        {
            "BepInEx/config/a.cfg", "BepInEx/config/sub/b.cfg",
            "BepInEx/core/Auth-Name/c.dll", "BepInEx/monomod/Auth-Name/m.mm.dll",
            "BepInEx/patchers/Auth-Name/P/p.dll",
            "BepInEx/plugins/Auth-Name/X/X.dll", "BepInEx/plugins/Auth-Name/Y.dll",
        }.OrderBy(x => x, StringComparer.Ordinal), Targets(t));
    }

    [Fact]
    public void MapThunderstore_KeepMetaTrue_PutsMetaFilesInPluginFolder()
    {
        var t = ZipLayout.MapThunderstore(new[] { "manifest.json", "icon.png", "README.md", "CHANGELOG.md", "plugins/X.dll" }, "A-B", keepMeta: true);
        var targets = Targets(t);
        Assert.Contains("BepInEx/plugins/A-B/manifest.json", targets);
        Assert.Contains("BepInEx/plugins/A-B/icon.png", targets);
        Assert.Contains("BepInEx/plugins/A-B/README.md", targets);
        Assert.Contains("BepInEx/plugins/A-B/CHANGELOG.md", targets);
    }

    [Fact]
    public void MapThunderstore_KeepMetaFalse_DropsMetaAndPdb()
    {
        var t = ZipLayout.MapThunderstore(new[] { "manifest.json", "icon.png", "README.md", "plugins/X.dll", "plugins/X.pdb" }, "N", keepMeta: false);
        Assert.Equal(new[] { "BepInEx/plugins/N/X.dll" }, Targets(t));
    }

    [Fact]
    public void MapThunderstore_StripsBepInExPrefix()
    {
        var t = ZipLayout.MapThunderstore(new[] { "BepInEx/plugins/X/X.dll", "BepInEx/config/a.cfg" }, "N", keepMeta: true);
        Assert.Equal(new[] { "BepInEx/config/a.cfg", "BepInEx/plugins/N/X/X.dll" }, Targets(t));
    }

    [Fact]
    public void MapThunderstore_NormalizesBackslashesAndSkipsDirectoryEntries()
    {
        var t = ZipLayout.MapThunderstore(new[] { "plugins\\X\\X.dll", "plugins/", "plugins/X/" }, "N", keepMeta: true);
        var single = Assert.Single(t);
        Assert.Equal("BepInEx/plugins/N/X/X.dll", single.Target);
        Assert.Equal("plugins\\X\\X.dll", single.Entry); // original name kept so extraction can find the entry
    }

    [Fact]
    public void MapThunderstore_UnknownTopLevelFolderLandsInPluginFolder()
    {
        var t = ZipLayout.MapThunderstore(new[] { "Assets/bundle.assets", "loose.dll" }, "N", keepMeta: true);
        Assert.Equal(new[] { "BepInEx/plugins/N/Assets/bundle.assets", "BepInEx/plugins/N/loose.dll" }, Targets(t));
    }

    // ---- MapBepInExPack ----

    [Fact]
    public void MapBepInExPack_StripsWrapperFolder_AndSkipsFilesOutsideIt()
    {
        var t = ZipLayout.MapBepInExPack(new[]
        {
            "manifest.json", "icon.png", "BepInExPack_Valheim/BepInEx/core/BepInEx.Preloader.dll",
            "BepInExPack_Valheim/winhttp.dll", "BepInExPack_Valheim/BepInEx/config/BepInEx.cfg",
        });
        Assert.Equal(new[] { "BepInEx/config/BepInEx.cfg", "BepInEx/core/BepInEx.Preloader.dll", "winhttp.dll" }, Targets(t));
    }

    [Fact]
    public void MapBepInExPack_WithoutWrapper_KeepsPaths()
    {
        var t = ZipLayout.MapBepInExPack(new[] { "BepInEx/core/BepInEx.Preloader.dll", "winhttp.dll" });
        Assert.Equal(new[] { "BepInEx/core/BepInEx.Preloader.dll", "winhttp.dll" }, Targets(t));
    }

    [Fact]
    public void MapBepInExPack_WithoutPreloader_Throws() =>
        Assert.Throws<InvalidDataException>(() => ZipLayout.MapBepInExPack(new[] { "foo/bar.dll" }));

    // ---- DetectLocal ----

    [Fact]
    public void DetectLocal_ThunderstoreLayout_UsesManifestNameAndSkipsMeta()
    {
        var l = ZipLayout.DetectLocal(new[] { "manifest.json", "icon.png", "README.md", "plugins/X/X.dll", "config/a.cfg" }, "stem", "MyMod");
        Assert.Equal(LocalLayoutKind.Thunderstore, l.Kind);
        var g = Assert.Single(l.Groups);
        Assert.Equal("MyMod", g.FolderName);
        Assert.Equal(new[] { "BepInEx/config/a.cfg", "BepInEx/plugins/MyMod/X/X.dll" }, Targets(g.Files));
    }

    [Fact]
    public void DetectLocal_Thunderstore_FallsBackToZipStemWhenNoManifestName()
    {
        var l = ZipLayout.DetectLocal(new[] { "manifest.json", "plugins/X.dll" }, "my-zip", null);
        Assert.Equal("my-zip", Assert.Single(l.Groups).FolderName);
    }

    [Fact]
    public void DetectLocal_SingleWrapperFolderAroundThunderstorePackage_IsUnwrapped()
    {
        var l = ZipLayout.DetectLocal(new[] { "Foo-1.0.0/manifest.json", "Foo-1.0.0/plugins/Foo.dll", "Foo-1.0.0/config/f.cfg" }, "stem", "Foo");
        Assert.Equal(LocalLayoutKind.Thunderstore, l.Kind);
        Assert.Equal(new[] { "BepInEx/config/f.cfg", "BepInEx/plugins/Foo/Foo.dll" }, Targets(l.Groups[0].Files));
    }

    [Fact]
    public void DetectLocal_WrapperFolderWithTsRootsButNoManifest_IsUnwrapped()
    {
        var l = ZipLayout.DetectLocal(new[] { "Wrapper/plugins/Foo.dll" }, "stem", null);
        Assert.Equal(LocalLayoutKind.Thunderstore, l.Kind);
        Assert.Equal(new[] { "BepInEx/plugins/stem/Foo.dll" }, Targets(l.Groups[0].Files));
    }

    [Fact]
    public void DetectLocal_SingleFolderWithDll_IsOneGroupNamedAfterFolder()
    {
        var l = ZipLayout.DetectLocal(new[] { "Name/Name.dll", "Name/data/x.json" }, "stem", null);
        Assert.Equal(LocalLayoutKind.Folders, l.Kind);
        var g = Assert.Single(l.Groups);
        Assert.Equal("Name", g.FolderName);
        Assert.Equal(new[] { "BepInEx/plugins/Name/Name.dll", "BepInEx/plugins/Name/data/x.json" }, Targets(g.Files));
    }

    [Fact]
    public void DetectLocal_TwoFoldersPlusLooseTxt_MakesTwoGroupsAndSkipsTxt()
    {
        var l = ZipLayout.DetectLocal(new[]
        {
            "PovEpicRings/PovEpicRings.dll", "PovLevelStars/PovLevelStars.dll", "BACA-DULU.txt",
        }, "friend", null);
        Assert.Equal(LocalLayoutKind.Folders, l.Kind);
        Assert.Equal(new[] { "PovEpicRings", "PovLevelStars" }, l.Groups.Select(g => g.FolderName).OrderBy(x => x).ToArray());
        Assert.DoesNotContain(l.Groups.SelectMany(g => g.Files), f => f.Entry == "BACA-DULU.txt");
        Assert.Equal(2, l.Groups.Sum(g => g.Files.Count));
    }

    [Fact]
    public void DetectLocal_LooseDlls_GoToZipStemFolder()
    {
        var l = ZipLayout.DetectLocal(new[] { "A.dll", "B.dll", "notes.txt" }, "my.pack", null);
        Assert.Equal(LocalLayoutKind.LooseDlls, l.Kind);
        var g = Assert.Single(l.Groups);
        Assert.Equal("my.pack", g.FolderName);
        Assert.Contains("BepInEx/plugins/my.pack/A.dll", Targets(g.Files));
        Assert.Contains("BepInEx/plugins/my.pack/B.dll", Targets(g.Files));
    }

    [Fact]
    public void DetectLocal_LooseDllsAndAssetFolder_AssetFolderJoinsZipStemPlugin()
    {
        var l = ZipLayout.DetectLocal(new[] { "A.dll", "assets/tex.png" }, "stem", null);
        var g = Assert.Single(l.Groups);
        Assert.Equal("stem", g.FolderName);
        Assert.Contains("BepInEx/plugins/stem/assets/tex.png", Targets(g.Files));
    }

    [Fact]
    public void DetectLocal_NormalizesBackslashEntryNames()
    {
        var l = ZipLayout.DetectLocal(new[] { "Name\\Name.dll" }, "stem", null);
        var g = Assert.Single(l.Groups);
        Assert.Equal("Name", g.FolderName);
        Assert.Equal("BepInEx/plugins/Name/Name.dll", g.Files[0].Target);
    }

    [Theory]
    [InlineData("Name/Name.pdb")]
    [InlineData("Name/README.md")]
    [InlineData("Name/readme.txt")]
    [InlineData("Name/CHANGELOG.md")]
    [InlineData("Name/icon.png")]
    public void DetectLocal_SkipsMetaAndSymbolFiles(string skipped)
    {
        var l = ZipLayout.DetectLocal(new[] { "Name/Name.dll", skipped }, "stem", null);
        Assert.Equal("BepInEx/plugins/Name/Name.dll", Assert.Single(Assert.Single(l.Groups).Files).Target);
    }

    [Fact]
    public void DetectLocal_EmptyZip_Throws() =>
        Assert.Throws<InvalidDataException>(() => ZipLayout.DetectLocal(new[] { "dir/" }, "s", null));

    [Fact]
    public void DetectLocal_OnlyMetaFiles_Throws() =>
        Assert.Throws<InvalidDataException>(() => ZipLayout.DetectLocal(new[] { "README.md", "icon.png" }, "s", null));

    [Fact]
    public void DetectLocal_NoDll_Throws() =>
        Assert.Throws<InvalidDataException>(() => ZipLayout.DetectLocal(new[] { "Name/data.json" }, "s", null));

    // ---- ForDll / Sanitize / OwnedFolders ----

    [Fact]
    public void ForDll_UsesStemAsFolder()
    {
        var l = ZipLayout.ForDll("/some/dir/My Mod.dll");
        Assert.Equal(LocalLayoutKind.SingleDll, l.Kind);
        Assert.Equal("My Mod", l.Groups[0].FolderName);
        Assert.Equal("BepInEx/plugins/My Mod/My Mod.dll", l.Groups[0].Files[0].Target);
    }

    [Theory]
    [InlineData("a/b", "a_b")]
    [InlineData("  x:y  ", "x_y")]
    [InlineData("..", "plugin")]
    [InlineData("", "plugin")]
    [InlineData("name.", "name")]
    public void SanitizeFolderName_ReplacesInvalidCharsAndNeverReturnsEmpty(string input, string expected) =>
        Assert.Equal(expected, ZipLayout.SanitizeFolderName(input));

    [Fact]
    public void OwnedFolders_ReturnsDistinctModFoldersOnly_NotConfig()
    {
        var owned = ZipLayout.OwnedFolders(new[]
        {
            new InstallTarget("a", "BepInEx/plugins/A/x.dll"),
            new InstallTarget("b", "BepInEx/plugins/A/sub/y.dll"),
            new InstallTarget("c", "BepInEx/patchers/A/p.dll"),
            new InstallTarget("d", "BepInEx/config/a.cfg"),
            new InstallTarget("e", "BepInEx/plugins/loose.dll"), // directly in plugins: not owned
        });
        Assert.Equal(new[] { "BepInEx/patchers/A", "BepInEx/plugins/A" }, owned.ToArray());
    }
}

public class PackageInstallerLocalTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private Profile NewProfile() => ZipBuilder.NewProfile(_tmp);

    [Fact]
    public void InstallLocalFile_Thunderstore_MapsPluginsUnderManifestNameAndConfigFlat()
    {
        var p = NewProfile();
        var zip = ZipBuilder.BuildFile(_tmp.Combine("MyZip.zip"),
            ("manifest.json", ZipBuilder.ManifestJson("MyMod", "1.2.3", "Auth-Dep-1.0.0")),
            ("icon.png", "png"), ("README.md", "readme"),
            ("plugins/X/X.dll", "dll"), ("config/a.cfg", "cfg"));

        var entries = PackageInstaller.InstallLocalFile(p, zip);

        var e = Assert.Single(entries);
        Assert.Equal("MyMod", e.Id);
        Assert.Equal("1.2.3", e.Version);
        Assert.Equal(ModKind.Plugin, e.Kind);
        Assert.Equal(ModSource.Local, e.Source);
        Assert.Equal(new[] { "BepInEx/plugins/MyMod" }, e.Folders.ToArray());
        Assert.Equal(new[] { "Auth-Dep-1.0.0" }, e.Dependencies.ToArray());
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "MyMod", "X", "X.dll")));
        Assert.True(File.Exists(Path.Combine(p.ConfigDir, "a.cfg")));
        Assert.False(File.Exists(Path.Combine(p.PluginsDir, "MyMod", "manifest.json")));
        Assert.False(File.Exists(Path.Combine(p.PluginsDir, "MyMod", "icon.png")));
    }

    [Fact]
    public void InstallLocalFile_FriendZip_InstallsTwoPluginsAndIgnoresTxt()
    {
        var p = NewProfile();
        var zip = ZipBuilder.BuildFile(_tmp.Combine("friend.zip"),
            ("PovEpicRings/PovEpicRings.dll", "1"), ("PovLevelStars/PovLevelStars.dll", "2"), ("BACA-DULU.txt", "hi"));

        var entries = PackageInstaller.InstallLocalFile(p, zip, sha256: "abc");

        Assert.Equal(new[] { "PovEpicRings", "PovLevelStars" }, entries.Select(e => e.Id).OrderBy(x => x).ToArray());
        Assert.All(entries, e => Assert.Equal("abc", e.Sha256));
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "PovEpicRings", "PovEpicRings.dll")));
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "PovLevelStars", "PovLevelStars.dll")));
        Assert.False(Directory.EnumerateFiles(p.Root, "BACA-DULU.txt", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public void InstallLocalFile_LooseDlls_InstalledUnderZipStem()
    {
        var p = NewProfile();
        var zip = ZipBuilder.BuildFile(_tmp.Combine("Loose.zip"), ("A.dll", "a"), ("B.dll", "b"));
        var e = Assert.Single(PackageInstaller.InstallLocalFile(p, zip));
        Assert.Equal("Loose", e.Id);
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "Loose", "A.dll")));
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "Loose", "B.dll")));
    }

    [Fact]
    public void InstallLocalFile_BareDll_CopiedIntoStemFolder()
    {
        var p = NewProfile();
        var dll = _tmp.Write("src/Bare.dll", "bytes");
        var e = Assert.Single(PackageInstaller.InstallLocalFile(p, dll));
        Assert.Equal("Bare", e.Id);
        Assert.Equal(new[] { "BepInEx/plugins/Bare" }, e.Folders.ToArray());
        Assert.Equal("bytes", File.ReadAllText(Path.Combine(p.PluginsDir, "Bare", "Bare.dll")));
    }

    [Fact]
    public void InstallLocalFile_UnsupportedExtension_Throws()
    {
        var p = NewProfile();
        var f = _tmp.Write("x.txt", "x");
        Assert.Throws<InvalidDataException>(() => PackageInstaller.InstallLocalFile(p, f));
    }

    [Fact]
    public void InstallLocalFile_Reinstall_ReplacesOldFolderContents()
    {
        var p = NewProfile();
        var z1 = ZipBuilder.BuildFile(_tmp.Combine("Mod.zip"), ("Mod/Mod.dll", "v1"), ("Mod/old.txt", "old"));
        PackageInstaller.InstallLocalFile(p, z1);
        var z2 = ZipBuilder.BuildFile(_tmp.Combine("Mod2", "Mod.zip"), ("Mod/Mod.dll", "v2"));
        PackageInstaller.InstallLocalFile(p, z2);
        Assert.Equal("v2", File.ReadAllText(Path.Combine(p.PluginsDir, "Mod", "Mod.dll")));
        Assert.False(File.Exists(Path.Combine(p.PluginsDir, "Mod", "old.txt")));
    }

    [Fact]
    public void InstallLocalFile_ExistingConfig_IsNotOverwrittenByPackageDefault()
    {
        var p = NewProfile();
        File.WriteAllText(Path.Combine(p.ConfigDir, "a.cfg"), "user");
        var zip = ZipBuilder.BuildFile(_tmp.Combine("M.zip"), ("manifest.json", ZipBuilder.ManifestJson("M", "1.0.0")),
            ("plugins/M.dll", "d"), ("config/a.cfg", "default"), ("config/b.cfg", "newcfg"));
        PackageInstaller.InstallLocalFile(p, zip);
        Assert.Equal("user", File.ReadAllText(Path.Combine(p.ConfigDir, "a.cfg")));
        Assert.Equal("newcfg", File.ReadAllText(Path.Combine(p.ConfigDir, "b.cfg")));
    }

    [Fact]
    public void InstallLocalFile_SingleWrapperAroundThunderstorePackage_IsUnwrapped()
    {
        var p = NewProfile();
        var zip = ZipBuilder.BuildFile(_tmp.Combine("W.zip"),
            ("Foo-1.0.0/manifest.json", ZipBuilder.ManifestJson("Foo", "1.0.0")),
            ("Foo-1.0.0/plugins/Foo.dll", "d"));
        var e = Assert.Single(PackageInstaller.InstallLocalFile(p, zip));
        Assert.Equal("Foo", e.Id);
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "Foo", "Foo.dll")));
    }

    [Fact]
    public void InstallLocalFile_BackslashEntryNames_AreExtractedToNormalizedPaths()
    {
        var p = NewProfile();
        var zip = ZipBuilder.BuildFile(_tmp.Combine("B.zip"), ("Name\\Name.dll", "d"), ("Name\\sub\\x.json", "j"));
        PackageInstaller.InstallLocalFile(p, zip);
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "Name", "Name.dll")));
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "Name", "sub", "x.json")));
    }

    [Fact]
    public void InstallLocalFile_BepInExPrefixInThunderstoreZip_IsStripped()
    {
        var p = NewProfile();
        var zip = ZipBuilder.BuildFile(_tmp.Combine("P.zip"), ("manifest.json", ZipBuilder.ManifestJson("P", "1.0.0")),
            ("BepInEx/plugins/P.dll", "d"), ("BepInEx/config/p.cfg", "c"));
        PackageInstaller.InstallLocalFile(p, zip);
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "P", "P.dll")));
        Assert.True(File.Exists(Path.Combine(p.ConfigDir, "p.cfg")));
        Assert.False(Directory.Exists(Path.Combine(p.BepInExDir, "BepInEx")));
    }

    [Fact]
    public void InstallLocalFile_ZipSlipEscapingProfile_ThrowsAndWritesNothingOutside()
    {
        var p = NewProfile();
        var zip = ZipBuilder.BuildFile(_tmp.Combine("evil.zip"),
            ("manifest.json", ZipBuilder.ManifestJson("Evil", "1.0.0")),
            ("plugins/../../../../../../evil.dll", "x"));
        Assert.Throws<InvalidDataException>(() => PackageInstaller.InstallLocalFile(p, zip));
        AssertNothingEscaped();
    }

    [Fact]
    public void InstallLocalFile_ZipSlipWindowsDriveEntry_Throws()
    {
        var p = NewProfile();
        var zip = ZipBuilder.BuildFile(_tmp.Combine("drive.zip"),
            ("manifest.json", ZipBuilder.ManifestJson("Evil", "1.0.0")), ("plugins/C:/evil.dll", "x"));
        Assert.Throws<InvalidDataException>(() => PackageInstaller.InstallLocalFile(p, zip));
    }

    [Fact]
    public void InstallLocalFile_DotDotEntryInFolderLayout_NeverEscapesProfile()
    {
        // "../evil.dll" is neutralised by folder sanitising; the requirement is that nothing lands outside the profile.
        var p = NewProfile();
        var zip = ZipBuilder.BuildFile(_tmp.Combine("dd.zip"), ("../evil.dll", "x"));
        try { PackageInstaller.InstallLocalFile(p, zip); }
        catch (InvalidDataException) { /* rejecting is also fine */ }
        AssertNothingEscaped();
    }

    [Fact]
    public void InstallLocalFile_AbsolutePathEntry_NeverEscapesProfile()
    {
        var p = NewProfile();
        var abs = _tmp.Combine("outside-abs", "evil.dll");
        var zip = ZipBuilder.BuildFile(_tmp.Combine("abs.zip"), (abs, "x"));
        try { PackageInstaller.InstallLocalFile(p, zip); }
        catch (InvalidDataException) { }
        Assert.False(File.Exists(abs));
        AssertNothingEscaped();
    }

    private void AssertNothingEscaped()
    {
        // Only the profile dir and our own zip files may exist in the temp root.
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_tmp.Path)!, "evil.dll")));
        Assert.False(File.Exists(_tmp.Combine("evil.dll")));
        Assert.False(File.Exists(_tmp.Combine("profiles", "evil.dll")));
        var outside = Directory.EnumerateFiles(_tmp.Path, "evil.dll", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(_tmp.Combine("profiles", "p") + Path.DirectorySeparatorChar)).ToList();
        Assert.Empty(outside);
    }

    // ---- Thunderstore packages / BepInExPack ----

    [Fact]
    public void InstallThunderstoreZip_UsesAuthorNameFolder_KeepsMeta_PatchersAndFlatConfig()
    {
        var p = NewProfile();
        var zip = ZipBuilder.BuildFile(_tmp.Combine("pkg.zip"),
            ("manifest.json", ZipBuilder.ManifestJson("Name", "2.0.0", "Other-Dep-1.0.0", "denikson-BepInExPack_Valheim-5.4.2202")),
            ("README.md", "r"), ("icon.png", "i"),
            ("plugins/Name.dll", "d"), ("patchers/Pat.dll", "p"), ("config/name.cfg", "c"));
        var pkg = PackageRef.Parse("Auth-Name-2.0.0");

        var e = PackageInstaller.InstallThunderstoreZip(p, zip, pkg, ModSource.Thunderstore);

        Assert.Equal("Auth-Name", e.Id);
        Assert.Equal("2.0.0", e.Version);
        Assert.Equal(ModKind.Package, e.Kind);
        Assert.Equal(new[] { "BepInEx/patchers/Auth-Name", "BepInEx/plugins/Auth-Name" }, e.Folders.ToArray());
        Assert.Equal(2, e.Dependencies.Count);
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "Auth-Name", "Name.dll")));
        Assert.True(File.Exists(Path.Combine(p.PluginsDir, "Auth-Name", "manifest.json")));
        Assert.True(File.Exists(Path.Combine(p.PatchersDir, "Auth-Name", "Pat.dll")));
        Assert.True(File.Exists(Path.Combine(p.ConfigDir, "name.cfg")));
    }

    [Fact]
    public void InstallThunderstoreZip_ExistingConfig_IsKept()
    {
        var p = NewProfile();
        File.WriteAllText(Path.Combine(p.ConfigDir, "name.cfg"), "mine");
        var zip = ZipBuilder.BuildFile(_tmp.Combine("pkg.zip"), ("manifest.json", ZipBuilder.ManifestJson("Name", "1.0.0")),
            ("plugins/Name.dll", "d"), ("config/name.cfg", "default"));
        PackageInstaller.InstallThunderstoreZip(p, zip, PackageRef.Parse("A-Name-1.0.0"), ModSource.Thunderstore);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(p.ConfigDir, "name.cfg")));
    }

    [Fact]
    public void InstallBepInExPack_ExtractsIntoProfileRoot_WithoutWrapperFolder()
    {
        var p = new Profile("p", _tmp.Combine("prof"));
        var zipPath = _tmp.WriteBytes("pack.zip", ZipBuilder.BepInExPack());
        var e = PackageInstaller.InstallBepInExPack(p, zipPath, PackageRef.Parse("denikson-BepInExPack_Valheim-5.4.2360"));
        Assert.Equal(ModKind.BepInEx, e.Kind);
        Assert.True(p.HasBepInEx);
        Assert.True(File.Exists(Path.Combine(p.Root, "winhttp.dll")));
        Assert.False(Directory.Exists(Path.Combine(p.Root, "BepInExPack_Valheim")));
    }

    [Fact]
    public void Uninstall_BepInEx_Throws()
    {
        var p = NewProfile();
        Assert.Throws<InvalidOperationException>(() => PackageInstaller.Uninstall(p, new ModEntry { Kind = ModKind.BepInEx }));
    }

    [Fact]
    public void Uninstall_RemovesOwnedFoldersButLeavesConfig()
    {
        var p = NewProfile();
        var zip = ZipBuilder.BuildFile(_tmp.Combine("M.zip"), ("manifest.json", ZipBuilder.ManifestJson("M", "1.0.0")),
            ("plugins/M.dll", "d"), ("config/m.cfg", "c"));
        var e = Assert.Single(PackageInstaller.InstallLocalFile(p, zip));
        PackageInstaller.Uninstall(p, e);
        Assert.False(Directory.Exists(Path.Combine(p.PluginsDir, "M")));
        Assert.True(File.Exists(Path.Combine(p.ConfigDir, "m.cfg")));
    }

    [Fact]
    public void EnsureDoorstopInGame_CopiesOnlyMissingFiles()
    {
        var p = new Profile("p", _tmp.Combine("prof"));
        Directory.CreateDirectory(p.Root);
        File.WriteAllText(Path.Combine(p.Root, "winhttp.dll"), "new");
        File.WriteAllText(Path.Combine(p.Root, "doorstop_config.ini"), "new-ini");
        var game = _tmp.Combine("game");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, "winhttp.dll"), "existing");
        var copied = PackageInstaller.EnsureDoorstopInGame(p, game);
        Assert.Equal(new[] { "doorstop_config.ini" }, copied.ToArray());
        Assert.Equal("existing", File.ReadAllText(Path.Combine(game, "winhttp.dll")));
    }
}
