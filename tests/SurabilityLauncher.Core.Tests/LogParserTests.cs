using SurabilityLauncher.Core.Logs;
using SurabilityLauncher.Core.Profiles;
using Xunit;

namespace SurabilityLauncher.Core.Tests;

public class LogParserTests
{
    private static LogReport Fixture() => LogParser.ParseFile(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LogOutput.log"));

    [Fact]
    public void Fixture_ParsesHeaderFields()
    {
        var r = Fixture();
        // The fixture is sanitized: the BepInEx version in the header line is a placeholder address-like string.
        Assert.Equal("5.4.23.6", r.BepInExVersion);
        Assert.Equal("11/27/2026 2:05:43 PM", r.Date);
        Assert.Equal("5.4.2360", r.PackVersion);
        Assert.Equal("1.0.32", r.ValheimVersion);
        Assert.Equal(75, r.PluginsToLoad);
    }

    [Fact]
    public void Fixture_Loads75PluginsWithNamesVersionsAndGuids()
    {
        var r = Fixture();
        Assert.Equal(75, r.Loaded.Count);
        Assert.Equal(new LoadedPlugin("SeneaL API Early", "1.2.0", "__seneaL.valheim.api.early"), r.Loaded[0]);
        Assert.Contains(new LoadedPlugin("Craft From Containers", "4.1.0", "aedenthorn.CraftFromContainers"), r.Loaded);
        Assert.All(r.Loaded, l =>
        {
            Assert.False(string.IsNullOrWhiteSpace(l.Name));
            Assert.False(string.IsNullOrWhiteSpace(l.Version));
            Assert.False(string.IsNullOrWhiteSpace(l.Guid));
        });
    }

    [Fact]
    public void Fixture_ErrorGroupCountsSumTo11_WithAtMostThreeSamplesEach()
    {
        var r = Fixture();
        Assert.Equal(11, r.TotalErrors);
        Assert.Equal(11, r.ErrorGroups.Sum(g => g.Count));
        Assert.All(r.ErrorGroups, g => Assert.InRange(g.Samples.Count, 1, LogParser.SamplesPerGroup));
        Assert.All(r.ErrorGroups, g => Assert.True(g.Samples.Count <= g.Count));
    }

    [Fact]
    public void Fixture_ErrorsGroupedBySource_AndSortedByCountDescending()
    {
        var r = Fixture();
        var steady = r.ErrorGroups.Single(g => g.Source == "SteadyFrame");
        Assert.Equal(5, steady.Count);
        Assert.Equal(3, steady.Samples.Count);
        Assert.Equal(3, r.ErrorGroups.Single(g => g.Source == "ValheimRAFT").Count);
        Assert.Equal(3, r.ErrorGroups.Single(g => g.Source == "Unity Log").Count);
        var counts = r.ErrorGroups.Select(g => g.Count).ToArray();
        Assert.Equal(counts.OrderByDescending(c => c).ToArray(), counts);
    }

    [Fact]
    public void Fixture_HasNoLoadIssues() => Assert.Empty(Fixture().Issues);

    [Fact]
    public void Parse_SkippingLine_IsIssue()
    {
        var r = LogParser.Parse("[Warning:   BepInEx] Skipping [Foo] because it has a dependency that was not loaded. See previous errors for details.\n");
        var i = Assert.Single(r.Issues);
        Assert.Equal("Dilewati", i.Kind);
        Assert.StartsWith("Skipping [Foo]", i.Message);
    }

    [Fact]
    public void Parse_MissingDependencies_IsIssue()
    {
        var r = LogParser.Parse("[Error  :   BepInEx] Could not load [Foo 1.0] because it has missing dependencies: Bar (v1.2)\n");
        Assert.Equal("Dependensi kurang", Assert.Single(r.Issues).Kind);
        Assert.Equal(1, r.TotalErrors); // still counted as an error as well
    }

    [Fact]
    public void Parse_CouldNotBeInstantiated_IsIssue()
    {
        var r = LogParser.Parse("[Error  :   BepInEx] Failed to load plugin: Type X could not be instantiated\n");
        Assert.Equal("Gagal dimuat", Assert.Single(r.Issues).Kind);
    }

    [Fact]
    public void Parse_VersionMismatch_IsIssue()
    {
        var r = LogParser.Parse("[Warning:Foo] VERSION MISMATCH: client 1.0 server 1.1\n");
        Assert.Equal("Versi tidak cocok", Assert.Single(r.Issues).Kind);
    }

    [Fact]
    public void Parse_FatalAndErrorWithSameSource_AreSeparateGroups_FatalFirst()
    {
        var r = LogParser.Parse("[Error  :Foo] e1\n[Error  :Foo] e2\n[Fatal  :Foo] f1\n");
        Assert.Equal(new[] { "Fatal", "Error" }, r.ErrorGroups.Select(g => g.Level).ToArray());
        Assert.Equal(new[] { 1, 2 }, r.ErrorGroups.Select(g => g.Count).ToArray());
    }

    [Fact]
    public void Parse_Samples_AreCappedButCountKeepsGrowing()
    {
        var text = string.Join("\n", Enumerable.Range(1, 10).Select(i => $"[Error  :Foo] boom {i}"));
        var g = Assert.Single(LogParser.Parse(text).ErrorGroups);
        Assert.Equal(10, g.Count);
        Assert.Equal(new[] { "boom 1", "boom 2", "boom 3" }, g.Samples.ToArray());
    }

    [Fact]
    public void Parse_StackTraceLines_AreAppendedToTheLastSample()
    {
        var r = LogParser.Parse("[Error  : Unity Log] NullReferenceException: oops\n  at Foo.Bar () [0x00000]\n  at Baz () [0x00001]\n[Info   :Foo] fine\n");
        var g = Assert.Single(r.ErrorGroups);
        Assert.Contains("at Foo.Bar", g.Samples[0]);
        Assert.Contains("at Baz", g.Samples[0]);
        Assert.Equal(1, g.Count);
    }

    [Fact]
    public void Parse_HandlesCrLfAndEmptyInput()
    {
        var r = LogParser.Parse("[Message:   BepInEx] 2 plugins to load\r\n[Info   :   BepInEx] Loading [A 1.0.0] (a.guid)\r\n");
        Assert.Equal(2, r.PluginsToLoad);
        Assert.Equal(new LoadedPlugin("A", "1.0.0", "a.guid"), Assert.Single(r.Loaded));
        var empty = LogParser.Parse("");
        Assert.Empty(empty.Loaded);
        Assert.Null(empty.PluginsToLoad);
    }

    [Fact]
    public void Parse_SinglePluralForm_PluginToLoad()
    {
        Assert.Equal(1, LogParser.Parse("[Info   :   BepInEx] 1 plugin to load\n").PluginsToLoad);
    }

    [Fact]
    public void Parse_LoadingLineWithoutGuid_HasNullGuid()
    {
        var p = Assert.Single(LogParser.Parse("[Info   :   BepInEx] Loading [Name With Spaces 2.0.1]\n").Loaded);
        Assert.Equal("Name With Spaces", p.Name);
        Assert.Equal("2.0.1", p.Version);
        Assert.Null(p.Guid);
    }

    // ---- EnabledButNotLoaded ----

    [Fact]
    public void EnabledButNotLoaded_ReportsModsWhoseGuidsNeverLoaded_IgnoresLibraries()
    {
        var report = Fixture();
        var loadedGuid = report.Loaded[0].Guid!;
        var mods = new (ModEntry, IReadOnlyCollection<string>)[]
        {
            (new ModEntry { Id = "A-Loaded" }, new[] { loadedGuid.ToUpperInvariant() }), // case-insensitive
            (new ModEntry { Id = "B-Missing" }, new[] { "not.in.log" }),
            (new ModEntry { Id = "C-Library" }, Array.Empty<string>()),
            (new ModEntry { Id = "D-Multi" }, new[] { "nope", loadedGuid }), // any guid loaded is enough
        };
        Assert.Equal(new[] { "B-Missing" }, LogParser.EnabledButNotLoaded(report, mods).ToArray());
    }
}
