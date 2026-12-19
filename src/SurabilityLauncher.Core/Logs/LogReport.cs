using System.Text.RegularExpressions;
using SurabilityLauncher.Core.Profiles;

namespace SurabilityLauncher.Core.Logs;

public sealed record LoadedPlugin(string Name, string Version, string? Guid);

public sealed record LogIssue(string Kind, string Message);

public sealed class ErrorGroup
{
    public string Source { get; init; } = "";
    public string Level { get; init; } = "";
    public int Count { get; set; }
    public List<string> Samples { get; } = new();
}

public sealed class LogReport
{
    public string? BepInExVersion { get; set; }
    public string? Date { get; set; }
    public string? PackVersion { get; set; }
    public string? ValheimVersion { get; set; }
    public int? PluginsToLoad { get; set; }
    public List<LoadedPlugin> Loaded { get; } = new();
    public List<LogIssue> Issues { get; } = new();
    public List<ErrorGroup> ErrorGroups { get; } = new();
    public int TotalErrors => ErrorGroups.Sum(g => g.Count);
}

/// <summary>Parses BepInEx <c>LogOutput.log</c>: header, loaded plugins, load failures and Error/Fatal lines grouped by source.</summary>
public static partial class LogParser
{
    public const int SamplesPerGroup = 3;

    [GeneratedRegex(@"^\[(?<level>[A-Za-z]+)\s*:\s*(?<source>[^\]]*?)\s*\]\s?(?<msg>.*)$")]
    private static partial Regex LineRegex();

    [GeneratedRegex(@"^BepInEx (?<ver>\S+) - (?<game>.+?) \((?<date>.+)\)$")]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(@"^Loading \[(?<name>.+) (?<ver>[^\s\]]+)\](?: \((?<guid>[^)]*)\))?")]
    private static partial Regex LoadingRegex();

    [GeneratedRegex(@"BepInExPack Valheim version (?<ver>\S+)")]
    private static partial Regex PackRegex();

    [GeneratedRegex(@"^Valheim Version: (?<ver>\S+)")]
    private static partial Regex ValheimRegex();

    [GeneratedRegex(@"^(?<n>\d+) plugins? to load")]
    private static partial Regex CountRegex();

    public static LogReport ParseFile(string path)
    {
        // The game may still hold the file open for writing.
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return Parse(reader.ReadToEnd());
    }

    public static LogReport Parse(string text)
    {
        var report = new LogReport();
        var groups = new Dictionary<string, ErrorGroup>(StringComparer.Ordinal);
        ErrorGroup? lastGroup = null;

        foreach (var rawLine in text.Replace("\r\n", "\n").Split('\n'))
        {
            var m = LineRegex().Match(rawLine);
            if (!m.Success)
            {
                // Continuation line (stack trace) of the previous error: append to its latest sample.
                if (lastGroup != null && rawLine.Length > 0 && lastGroup.Samples.Count > 0)
                {
                    var idx = lastGroup.Samples.Count - 1;
                    if (lastGroup.Samples[idx].Count(c => c == '\n') < 6)
                        lastGroup.Samples[idx] += "\n" + rawLine.TrimEnd();
                }
                continue;
            }

            var level = m.Groups["level"].Value;
            var source = m.Groups["source"].Value.Trim();
            var msg = m.Groups["msg"].Value.TrimEnd();
            lastGroup = null;

            if (source == "BepInEx")
            {
                Match h;
                if (report.BepInExVersion == null && (h = HeaderRegex().Match(msg)).Success)
                {
                    report.BepInExVersion = h.Groups["ver"].Value;
                    report.Date = h.Groups["date"].Value;
                }
                else if ((h = PackRegex().Match(msg)).Success) report.PackVersion = h.Groups["ver"].Value;
                else if ((h = ValheimRegex().Match(msg)).Success) report.ValheimVersion = h.Groups["ver"].Value;
                else if ((h = CountRegex().Match(msg)).Success) report.PluginsToLoad = int.Parse(h.Groups["n"].Value);
                else if ((h = LoadingRegex().Match(msg)).Success)
                    report.Loaded.Add(new LoadedPlugin(h.Groups["name"].Value, h.Groups["ver"].Value,
                        h.Groups["guid"].Success ? h.Groups["guid"].Value : null));
            }

            if (msg.StartsWith("Skipping [", StringComparison.Ordinal)) report.Issues.Add(new LogIssue("Dilewati", msg));
            else if (msg.Contains("missing dependencies", StringComparison.OrdinalIgnoreCase)) report.Issues.Add(new LogIssue("Dependensi kurang", msg));
            else if (msg.Contains("could not be instantiated", StringComparison.OrdinalIgnoreCase)) report.Issues.Add(new LogIssue("Gagal dimuat", msg));
            else if (msg.Contains("VERSION MISMATCH", StringComparison.OrdinalIgnoreCase)) report.Issues.Add(new LogIssue("Versi tidak cocok", msg));

            if (level.Equals("Error", StringComparison.OrdinalIgnoreCase) || level.Equals("Fatal", StringComparison.OrdinalIgnoreCase))
            {
                var key = $"{level}|{source}";
                if (!groups.TryGetValue(key, out var g))
                {
                    g = new ErrorGroup { Source = source, Level = level };
                    groups[key] = g;
                    report.ErrorGroups.Add(g);
                }
                g.Count++;
                if (g.Samples.Count < SamplesPerGroup)
                {
                    g.Samples.Add(msg);
                    lastGroup = g;
                }
            }
        }

        report.ErrorGroups.Sort((a, b) =>
        {
            var lv = string.Compare(b.Level, a.Level, StringComparison.Ordinal); // Fatal before Error
            return lv != 0 ? lv : b.Count.CompareTo(a.Count);
        });
        return report;
    }

    /// <summary>
    /// Enabled mods whose BepInPlugin GUIDs never appear in the "Loading [..]" list.
    /// Mods without any BepInPlugin (libraries like JsonDotNET) are ignored.
    /// </summary>
    public static IReadOnlyList<string> EnabledButNotLoaded(LogReport report, IEnumerable<(ModEntry Mod, IReadOnlyCollection<string> Guids)> enabledMods)
    {
        var loaded = new HashSet<string>(report.Loaded.Select(l => l.Guid ?? "").Where(g => g.Length > 0), StringComparer.OrdinalIgnoreCase);
        if (loaded.Count == 0) return Array.Empty<string>(); // log without GUIDs: can't tell reliably
        return enabledMods
            .Where(x => x.Guids.Count > 0 && !x.Guids.Any(loaded.Contains))
            .Select(x => x.Mod.Id)
            .ToList();
    }
}
