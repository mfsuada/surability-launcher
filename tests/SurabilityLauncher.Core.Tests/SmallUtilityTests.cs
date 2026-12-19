using System.Text.Json;
using SurabilityLauncher.Core.Game;
using SurabilityLauncher.Core.Import;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Updates;
using SurabilityLauncher.Core.Util;
using Xunit;

namespace SurabilityLauncher.Core.Tests;

public class PackageRefTests
{
    [Fact]
    public void TryParse_AuthorName()
    {
        Assert.True(PackageRef.TryParse("denikson-BepInExPack_Valheim", out var r));
        Assert.Equal("denikson", r.Author);
        Assert.Equal("BepInExPack_Valheim", r.Name);
        Assert.Null(r.Version);
        Assert.Equal("denikson-BepInExPack_Valheim", r.Id);
    }

    [Fact]
    public void TryParse_AuthorNameVersion_AndTrimsWhitespace()
    {
        Assert.True(PackageRef.TryParse("  Auth-Name-1.2.3 ", out var r));
        Assert.Equal("1.2.3", r.Version);
        Assert.Equal("Auth-Name-1.2.3", r.FullName);
        Assert.Equal("Auth-Name-1.2.3", r.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("OnlyName")]
    [InlineData("-Name")]
    [InlineData("Auth-")]
    [InlineData("A-B-notaversion")]
    [InlineData("A-B-1.2.3-extra")]
    [InlineData("A-B-1.x")]
    [InlineData("A-B--1")]
    public void TryParse_RejectsMalformed(string? text) => Assert.False(PackageRef.TryParse(text, out _));

    [Fact]
    public void Parse_Malformed_ThrowsFormatException() => Assert.Throws<FormatException>(() => PackageRef.Parse("nope"));
}

public class SemVerTests
{
    [Theory]
    [InlineData("1.0.0", "1.0.0", 0)]
    [InlineData("1.0.1", "1.0.0", 1)]
    [InlineData("1.0.0", "1.0.1", -1)]
    [InlineData("1.10.0", "1.9.0", 1)]   // numeric, not lexical
    [InlineData("2.0.0", "1.99.99", 1)]
    [InlineData("1.0", "1.0.0", 0)]      // missing segments are zero
    [InlineData("1.0.0.1", "1.0.0", 1)]
    public void Compare_OrdersNumerically(string a, string b, int sign) => Assert.Equal(sign, Math.Sign(SemVer.Compare(a, b)));

    [Fact]
    public void Compare_NullVersions_OrderBeforeAnyVersion()
    {
        Assert.Equal(0, SemVer.Compare(null, null));
        Assert.True(SemVer.Compare("1.0.0", null) > 0);
        Assert.True(SemVer.Compare(null, "0.0.1") < 0);
    }

    [Fact]
    public void Compare_UnparsableVersions_FallBackToCaseInsensitiveStringComparison()
    {
        Assert.Equal(0, SemVer.Compare("Garbage", "garbage"));
        Assert.NotEqual(0, SemVer.Compare("garbage", "other"));
        Assert.NotEqual(0, SemVer.Compare("1.0.0-beta", "1.0.0")); // not silently equal
    }

    [Theory]
    [InlineData("1.2.3", true)]
    [InlineData("1.-2.3", false)]
    [InlineData("a.b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TryParse_ValidatesNumericSegments(string? v, bool ok) => Assert.Equal(ok, SemVer.TryParse(v, out _));
}

public class JsonUtilTests
{
    [Fact]
    public void SanitizeControlChars_EscapesRawControlCharsInsideStrings_SoJsonParses()
    {
        var json = "{\"a\":\"line1\nline2\ttab\rcr\u0001x\"}";
        Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse(json));
        var fixedJson = JsonUtil.SanitizeControlChars(json);
        using var doc = JsonDocument.Parse(fixedJson);
        Assert.Equal("line1\nline2\ttab\rcr\u0001x", doc.RootElement.GetProperty("a").GetString());
        Assert.Contains("\\u0001", fixedJson);
    }

    [Fact]
    public void SanitizeControlChars_LeavesWhitespaceOutsideStringsUntouched()
    {
        var json = "{\n\t\"a\": 1,\r\n  \"b\": \"x\"\n}";
        Assert.Equal(json, JsonUtil.SanitizeControlChars(json));
    }

    [Fact]
    public void SanitizeControlChars_RespectsEscapedQuotesAndBackslashes()
    {
        var json = "{\"a\":\"he said \\\"hi\\\"\n\",\"b\":\"back\\\\\",\"c\":\"\n\"}";
        using var doc = JsonDocument.Parse(JsonUtil.SanitizeControlChars(json));
        Assert.Equal("he said \"hi\"\n", doc.RootElement.GetProperty("a").GetString());
        Assert.Equal("back\\", doc.RootElement.GetProperty("b").GetString());
        Assert.Equal("\n", doc.RootElement.GetProperty("c").GetString());
    }

    [Fact]
    public void DeserializeTolerant_StripsBom_AndReadsSnakeCase()
    {
        var t = JsonUtil.DeserializeTolerant<Install.PackageManifest>("\uFEFF{\"name\":\"N\",\"version_number\":\"1.2.3\",\"description\":\"a\nb\"}");
        Assert.Equal("1.2.3", t!.VersionNumber);
        Assert.Equal("a\nb", t.Description);
    }
}

public class GameLocatorTests
{
    [Fact]
    public void ParseLibraryFolders_UnescapesDoubleBackslashes_AndFindsEveryLibrary()
    {
        const string vdf = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n\t\t\"label\"\t\t\"\"\n\t\t\"apps\"\n\t\t{\n\t\t\t\"892970\"\t\t\"123\"\n\t\t}\n\t}\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\"D:\\\\SteamLibrary\"\n\t}\n}\n";
        Assert.Equal(new[] { @"C:\Program Files (x86)\Steam", @"D:\SteamLibrary" }, GameLocator.ParseLibraryFolders(vdf).ToArray());
    }

    [Fact]
    public void ParseLibraryFolders_NoPaths_ReturnsEmpty() => Assert.Empty(GameLocator.ParseLibraryFolders("\"libraryfolders\" { }"));

    [Fact]
    public void ParseInstallDir_ReadsInstalldirValue()
    {
        const string acf = "\"AppState\"\n{\n\t\"appid\"\t\t\"892970\"\n\t\"installdir\"\t\t\"Valheim\"\n\t\"name\"\t\t\"Valheim\"\n}";
        Assert.Equal("Valheim", GameLocator.ParseInstallDir(acf));
    }

    [Fact]
    public void ParseInstallDir_Missing_ReturnsNull() => Assert.Null(GameLocator.ParseInstallDir("\"AppState\" { }"));

    [Fact]
    public void FindGameDir_UsesSecondaryLibraryFromVdf()
    {
        using var tmp = new Support.TempDir();
        var steam = tmp.Combine("steam");
        var lib2 = tmp.Combine("lib2");
        Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
        File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), $"\"libraryfolders\" {{ \"1\" {{ \"path\" \"{lib2}\" }} }}");
        Directory.CreateDirectory(Path.Combine(lib2, "steamapps", "common", "ValheimCustom"));
        File.WriteAllText(Path.Combine(lib2, "steamapps", "appmanifest_892970.acf"), "\"AppState\" { \"installdir\" \"ValheimCustom\" }");
        Assert.Equal(Path.Combine(lib2, "steamapps", "common", "ValheimCustom"), GameLocator.FindGameDir(steam));
    }

    [Fact]
    public void FindGameDir_NullOrNoInstall_ReturnsNull()
    {
        using var tmp = new Support.TempDir();
        Assert.Null(GameLocator.FindGameDir(null));
        Assert.Null(GameLocator.FindGameDir(tmp.Path));
    }
}

public class ReleaseCheckerTests
{
    [Theory]
    [InlineData("v1.2.0", "1.1.9", true)]
    [InlineData("v1.10.0", "1.9.0", true)]
    [InlineData("1.0.1", "1.0.0", true)]
    [InlineData("v1.0.0", "1.0.0", false)]
    [InlineData("v1.0.0", "1.0.1", false)]
    [InlineData("v1.0.1", "1.0.0-beta.1", true)]   // prerelease suffix on the current version is ignored
    [InlineData("v1.0.1-beta", "1.0.0", false)]     // unparsable tag -> never notify
    [InlineData("latest", "1.0.0", false)]
    [InlineData("v1.0.0", "dev", false)]
    public void IsNewer(string tag, string current, bool expected) => Assert.Equal(expected, ReleaseChecker.IsNewer(tag, current));
}

public class FileUtilTests : IDisposable
{
    private readonly Support.TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void SafeCombine_ResolvesRelativePathInsideRoot()
    {
        var full = FileUtil.SafeCombine(_tmp.Path, "BepInEx/plugins/X/x.dll");
        Assert.Equal(Path.Combine(Path.GetFullPath(_tmp.Path), "BepInEx", "plugins", "X", "x.dll"), full);
    }

    [Fact]
    public void SafeCombine_AcceptsBackslashSeparators() =>
        Assert.Equal(Path.Combine(Path.GetFullPath(_tmp.Path), "a", "b", "c.txt"), FileUtil.SafeCombine(_tmp.Path, "a\\b\\c.txt"));

    [Theory]
    [InlineData("a/../b/c.txt")]
    [InlineData("a\\..\\b\\c.txt")]
    [InlineData("./a.txt")]
    [InlineData("a/./b.txt")]
    public void SafeCombine_RejectsAnyDotSegment_EvenWhenResultStaysInside(string rel) =>
        Assert.Throws<InvalidDataException>(() => FileUtil.SafeCombine(_tmp.Path, rel));

    [Theory]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000", true)]
    [InlineData("ABCDEFabcdef0123456789abcdef0123456789abcdef0123456789ABCDEF0123", true)]
    [InlineData("abc", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("zz00000000000000000000000000000000000000000000000000000000000000", false)]
    public void IsSha256Hex_RequiresExactly64HexChars(string? s, bool expected) => Assert.Equal(expected, FileUtil.IsSha256Hex(s));

    [Theory]
    [InlineData("../evil.dll")]
    [InlineData("a/../../evil.dll")]
    [InlineData("..\\evil.dll")]
    [InlineData("/etc/passwd")]
    [InlineData("\\evil.dll")]
    [InlineData("C:/evil.dll")]
    [InlineData("C:\\evil.dll")]
    [InlineData("..")]
    public void SafeCombine_RejectsEscapes(string rel) => Assert.Throws<InvalidDataException>(() => FileUtil.SafeCombine(_tmp.Path, rel));

    [Fact]
    public void SafeCombine_RejectsSiblingDirectorySharingPrefix()
    {
        var root = _tmp.Combine("prof");
        Directory.CreateDirectory(root);
        Assert.Throws<InvalidDataException>(() => FileUtil.SafeCombine(root, "../prof-evil/x.dll"));
    }

    [Fact]
    public void Sha256_MatchesKnownVector_AndFileVariantAgrees()
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes("abc");
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", FileUtil.Sha256(bytes));
        var f = _tmp.WriteBytes("f.bin", bytes);
        Assert.Equal(FileUtil.Sha256(bytes), FileUtil.Sha256OfFile(f));
    }

    [Fact]
    public void WriteAllTextAtomic_CreatesDirectoriesAndLeavesNoTmpFile()
    {
        var p = _tmp.Combine("a", "b", "c.json");
        FileUtil.WriteAllTextAtomic(p, "one");
        FileUtil.WriteAllTextAtomic(p, "two");
        Assert.Equal("two", File.ReadAllText(p));
        Assert.False(File.Exists(p + ".tmp"));
    }

    [Fact]
    public void DeleteDirectoryIfExists_RemovesReadOnlyFiles_AndIgnoresMissing()
    {
        var f = _tmp.Write("d/ro.txt", "x");
        File.SetAttributes(f, FileAttributes.ReadOnly);
        FileUtil.DeleteDirectoryIfExists(_tmp.Combine("d"));
        Assert.False(Directory.Exists(_tmp.Combine("d")));
        FileUtil.DeleteDirectoryIfExists(_tmp.Combine("never"));
    }

    [Fact]
    public void CopyDirectory_CopiesNestedFilesAndReportsBytes()
    {
        _tmp.Write("src/a.txt", "12345");
        _tmp.Write("src/sub/b.txt", "123");
        long total = 0;
        FileUtil.CopyDirectory(_tmp.Combine("src"), _tmp.Combine("dst"), b => total += b);
        Assert.Equal("123", File.ReadAllText(_tmp.Combine("dst", "sub", "b.txt")));
        Assert.Equal(8, total);
        Assert.Equal(8, FileUtil.DirectorySize(_tmp.Combine("dst")));
    }
}

public class R2ImportTests
{
    private const string ModsYml = @"- manifestVersion: 1
  name: denikson-BepInExPack_Valheim
  authorName: denikson
  displayName: BepInExPack_Valheim
  description: >-
    BepInEx pack for Valheim. Preconfigured and includes
    unstripped Unity libraries.
  versionNumber:
    major: 5
    minor: 4
    patch: 2202
  dependencies: []
  enabled: true
- manifestVersion: 1
  name: RandyKnapp-EpicLoot
  authorName: RandyKnapp
  description: >-
    Adds loot.
    Multiple lines folded.
  versionNumber:
    major: 0
    minor: 12
    patch: 3
  dependencies:
    - denikson-BepInExPack_Valheim-5.4.2202
    - RandyKnapp-Foo-1.0.0
  enabled: false
- name: Author-NoVersion
  enabled: true
- name: ''
  enabled: true
";

    [Fact]
    public void ParseModsYml_ReadsVersionDependenciesAndEnabledFlag_IgnoringUnknownFields()
    {
        var mods = R2Import.ParseModsYml(ModsYml);
        Assert.Equal(3, mods.Count); // empty name dropped
        var pack = mods[0];
        Assert.Equal("denikson-BepInExPack_Valheim", pack.Name);
        Assert.Equal("5.4.2202", pack.Version);
        Assert.True(pack.Enabled);
        Assert.Empty(pack.Dependencies);

        var epic = mods[1];
        Assert.Equal("RandyKnapp-EpicLoot", epic.Name);
        Assert.Equal("0.12.3", epic.Version); // numeric, not zero padded
        Assert.False(epic.Enabled);
        Assert.Equal(new[] { "denikson-BepInExPack_Valheim-5.4.2202", "RandyKnapp-Foo-1.0.0" }, epic.Dependencies.ToArray());
    }

    [Fact]
    public void ParseModsYml_MissingVersion_DefaultsToZero_AndEnabledDefaultsTrue()
    {
        var m = R2Import.ParseModsYml(ModsYml)[2];
        Assert.Equal("Author-NoVersion", m.Name);
        Assert.Equal("0.0.0", m.Version);
        Assert.True(m.Enabled);
        Assert.Empty(m.Dependencies);
    }

    [Fact]
    public void ParseModsYml_EmptyDocument_ReturnsEmpty() => Assert.Empty(R2Import.ParseModsYml(""));

    [Fact]
    public void ParseExport_ReadsProfileNameAndMods()
    {
        const string yaml = @"profileName: Surability
mods:
- name: Auth-Mod
  version:
    major: 1
    minor: 2
    patch: 3
  enabled: true
- name: Other-Mod
  version:
    major: 0
    minor: 0
    patch: 9
  enabled: false
";
        var (name, mods) = R2Import.ParseExport(yaml);
        Assert.Equal("Surability", name);
        Assert.Equal(2, mods.Count);
        Assert.Equal(new R2ModRef("Auth-Mod", "1.2.3", true, Array.Empty<string>()).Version, mods[0].Version);
        Assert.False(mods[1].Enabled);
        Assert.Equal("0.0.9", mods[1].Version);
    }

    [Fact]
    public void ParseExport_NoMods_ReturnsEmptyList()
    {
        var (name, mods) = R2Import.ParseExport("profileName: X\n");
        Assert.Equal("X", name);
        Assert.Empty(mods);
    }
}
