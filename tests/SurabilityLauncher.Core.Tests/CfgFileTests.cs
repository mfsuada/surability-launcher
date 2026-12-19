using System.Text;
using SurabilityLauncher.Core.Config;
using Xunit;

namespace SurabilityLauncher.Core.Tests;

public class CfgFileTests
{
    private const string Sample =
        "## Settings file was created by plugin Foo v1.0.0\r\n" +
        "## Plugin GUID: foo.guid\r\n" +
        "\r\n" +
        "[General]\r\n" +
        "\r\n" +
        "## Enable the thing.\r\n" +
        "## Second description line.\r\n" +
        "# Setting type: Boolean\r\n" +
        "# Default value: true\r\n" +
        "# Acceptable values: True, False\r\n" +
        "Enabled = true\r\n" +
        "\r\n" +
        "## How many.\r\n" +
        "# Setting type: Int32\r\n" +
        "# Default value: 5\r\n" +
        "# Acceptable value range: From 1 to 10\r\n" +
        "Count = 5\r\n" +
        "\r\n" +
        "[Other]\r\n" +
        "\r\n" +
        "## Name\r\n" +
        "# Setting type: String\r\n" +
        "# Default value: \r\n" +
        "Name = a = b\r\n";

    private static byte[] Utf8(string s, bool bom = false) =>
        (bom ? new byte[] { 0xEF, 0xBB, 0xBF } : Array.Empty<byte>()).Concat(new UTF8Encoding(false).GetBytes(s)).ToArray();

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void RoundTrip_UnchangedFile_IsByteIdentical(bool bom, bool trailingNewline)
    {
        var text = trailingNewline ? Sample : Sample.TrimEnd('\r', '\n');
        var bytes = Utf8(text, bom);
        Assert.Equal(bytes, CfgFile.Parse(bytes).ToBytes());
    }

    [Fact]
    public void RoundTrip_PreservesUnicodeAndUnknownLines()
    {
        var text = "[S]\r\nweird line without equals\r\n## désc ✓\r\nKey = nilai ✓\r\n";
        Assert.Equal(Utf8(text), CfgFile.Parse(Utf8(text)).ToBytes());
    }

    [Fact]
    public void Edit_OneValue_ChangesOnlyThatLine()
    {
        var cfg = CfgFile.Parse(Utf8(Sample));
        cfg.Find("General", "Count")!.Value = "7";
        var before = Sample.Split("\r\n");
        var after = Encoding.UTF8.GetString(cfg.ToBytes()).Split("\r\n");
        Assert.Equal(before.Length, after.Length);
        var diffs = before.Zip(after).Where(p => p.First != p.Second).ToList();
        var d = Assert.Single(diffs);
        Assert.Equal("Count = 5", d.First);
        Assert.Equal("Count = 7", d.Second);
    }

    [Fact]
    public void Edit_KeepsBomAndCrlf()
    {
        var cfg = CfgFile.Parse(Utf8(Sample, bom: true));
        cfg.Find("General", "Enabled")!.Value = "false";
        var bytes = cfg.ToBytes();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.Contains("Enabled = false\r\n", text);
        Assert.DoesNotContain("\n", text.Replace("\r\n", ""));
    }

    [Fact]
    public void Edit_MultilineValue_IsFlattenedToOneLine()
    {
        var cfg = CfgFile.Parse(Utf8(Sample));
        cfg.Find("Other", "Name")!.Value = "x\r\ny";
        Assert.Contains("Name = x y\r\n", Encoding.UTF8.GetString(cfg.ToBytes()));
    }

    [Fact]
    public void Edit_RevertingToOriginal_IsNotModified()
    {
        var cfg = CfgFile.Parse(Utf8(Sample));
        var e = cfg.Find("General", "Count")!;
        e.Value = "9";
        Assert.True(e.IsModified);
        e.Value = "5";
        Assert.False(e.IsModified);
        Assert.Equal(Utf8(Sample), cfg.ToBytes());
    }

    [Fact]
    public void Metadata_IsParsedForBooleanEntry()
    {
        var e = CfgFile.Parse(Utf8(Sample)).Find("General", "Enabled")!;
        Assert.Equal("true", e.Value);
        Assert.Equal("Enable the thing.\nSecond description line.", e.Description);
        Assert.Equal("Boolean", e.SettingType);
        Assert.True(e.IsBoolean);
        Assert.Equal("true", e.DefaultValue);
        Assert.Equal(new[] { "True", "False" }, e.AcceptableValues.ToArray());
        Assert.Null(e.AcceptableRange);
    }

    [Fact]
    public void Metadata_IsParsedForRangeEntry_AndDoesNotLeakToNextEntry()
    {
        var cfg = CfgFile.Parse(Utf8(Sample));
        var count = cfg.Find("General", "Count")!;
        Assert.Equal("From 1 to 10", count.AcceptableRange);
        Assert.Equal("Int32", count.SettingType);
        Assert.False(count.IsBoolean);
        Assert.Empty(count.AcceptableValues);
        var name = cfg.Find("Other", "Name")!;
        Assert.Null(name.AcceptableRange);
        Assert.Equal("How many.".Replace("How many.", "Name"), name.Description);
    }

    [Fact]
    public void Value_WithEqualsSign_KeepsEverythingAfterFirstEquals()
    {
        var e = CfgFile.Parse(Utf8(Sample)).Find("Other", "Name")!;
        Assert.Equal("a = b", e.Value);
    }

    [Fact]
    public void Sections_AreListedInOrder_AndEntriesBelongToTheirSection()
    {
        var cfg = CfgFile.Parse(Utf8(Sample));
        Assert.Equal(new[] { "General", "Other" }, cfg.Sections.ToArray());
        Assert.Equal(3, cfg.Entries.Count);
        Assert.Null(cfg.Find("Other", "Enabled"));
    }

    [Fact]
    public void Save_WritesFileAndResetsModifiedState()
    {
        var path = Path.Combine(Path.GetTempPath(), "cfg-" + Guid.NewGuid().ToString("N") + ".cfg");
        try
        {
            File.WriteAllBytes(path, Utf8(Sample));
            var cfg = CfgFile.Load(path);
            var e = cfg.Find("General", "Count")!;
            e.Value = "8";
            cfg.Save(path);
            Assert.False(e.IsModified);
            Assert.Equal("8", CfgFile.Load(path).Find("General", "Count")!.Value);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LfOnlyInput_IsNormalisedToCrlfOnWrite()
    {
        var cfg = CfgFile.Parse(Utf8("[S]\nA = 1\n"));
        Assert.Equal("[S]\r\nA = 1\r\n", Encoding.UTF8.GetString(cfg.ToBytes()));
    }
}
