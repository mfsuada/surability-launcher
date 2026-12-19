using System.Text;

namespace SurabilityLauncher.Core.Config;

/// <summary>One <c>Key = value</c> line of a BepInEx config, with the metadata comments above it.</summary>
public sealed class CfgEntry
{
    internal int LineIndex { get; set; }
    public string Section { get; init; } = "";
    public string Key { get; init; } = "";
    public string Value { get; set; } = "";
    public string OriginalValue { get; internal set; } = "";
    public string? Description { get; init; }
    public string? SettingType { get; init; }
    public string? DefaultValue { get; init; }
    public IReadOnlyList<string> AcceptableValues { get; init; } = Array.Empty<string>();
    public string? AcceptableRange { get; init; }

    public bool IsModified => !string.Equals(Value, OriginalValue, StringComparison.Ordinal);
    public bool IsBoolean => string.Equals(SettingType, "Boolean", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// BepInEx <c>.cfg</c> reader/writer. Keeps every line verbatim and only rewrites the value part of edited entries,
/// so comments, ordering and unknown lines survive a round trip. Writes CRLF like BepInEx.
/// </summary>
public sealed class CfgFile
{
    private readonly List<string> _lines;
    private readonly bool _hadBom;
    private readonly bool _trailingNewline;

    private CfgFile(List<string> lines, bool hadBom, bool trailingNewline, List<CfgEntry> entries)
    {
        _lines = lines;
        _hadBom = hadBom;
        _trailingNewline = trailingNewline;
        Entries = entries;
    }

    public IReadOnlyList<CfgEntry> Entries { get; }

    public IEnumerable<string> Sections => Entries.Select(e => e.Section).Distinct();

    public static CfgFile Load(string path) => Parse(File.ReadAllBytes(path));

    public static CfgFile Parse(byte[] bytes)
    {
        var hadBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = new UTF8Encoding(false).GetString(bytes, hadBom ? 3 : 0, bytes.Length - (hadBom ? 3 : 0));
        return Parse(text, hadBom);
    }

    public static CfgFile Parse(string text, bool hadBom = false)
    {
        var trailing = text.EndsWith('\n');
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        if (trailing) lines.RemoveAt(lines.Count - 1);

        var entries = new List<CfgEntry>();
        var section = "";
        var desc = new List<string>();
        string? type = null, def = null, range = null;
        var acceptable = new List<string>();

        void ResetMeta()
        {
            desc.Clear();
            acceptable.Clear();
            type = def = range = null;
        }

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                ResetMeta();
                continue;
            }
            if (line.StartsWith("##"))
            {
                desc.Add(line[2..].Trim());
                continue;
            }
            if (line.StartsWith('#'))
            {
                var c = line[1..].Trim();
                if (TryMeta(c, "Setting type:", out var v)) type = v;
                else if (TryMeta(c, "Default value:", out v)) def = v;
                else if (TryMeta(c, "Acceptable values:", out v))
                    acceptable.AddRange(v.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0));
                else if (TryMeta(c, "Acceptable value range:", out v)) range = v;
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var raw = lines[i];
            var rawEq = raw.IndexOf('=');
            var value = raw[(rawEq + 1)..].Trim();
            entries.Add(new CfgEntry
            {
                LineIndex = i,
                Section = section,
                Key = raw[..rawEq].Trim(),
                Value = value,
                OriginalValue = value,
                Description = desc.Count > 0 ? string.Join("\n", desc) : null,
                SettingType = type,
                DefaultValue = def,
                AcceptableValues = acceptable.ToList(),
                AcceptableRange = range,
            });
            ResetMeta();
        }
        return new CfgFile(lines, hadBom, trailing, entries);
    }

    private static bool TryMeta(string comment, string prefix, out string value)
    {
        if (comment.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = comment[prefix.Length..].Trim();
            return true;
        }
        value = "";
        return false;
    }

    public CfgEntry? Find(string section, string key) =>
        Entries.FirstOrDefault(e => e.Section == section && string.Equals(e.Key, key, StringComparison.Ordinal));

    public string ToText()
    {
        foreach (var e in Entries.Where(e => e.IsModified))
        {
            var raw = _lines[e.LineIndex];
            var eq = raw.IndexOf('=');
            _lines[e.LineIndex] = $"{raw[..eq].TrimEnd()} = {e.Value.Replace("\r", "").Replace("\n", " ")}";
        }
        var sb = new StringBuilder();
        for (var i = 0; i < _lines.Count; i++)
        {
            sb.Append(_lines[i]);
            if (i < _lines.Count - 1 || _trailingNewline) sb.Append("\r\n");
        }
        return sb.ToString();
    }

    public byte[] ToBytes()
    {
        var body = new UTF8Encoding(false).GetBytes(ToText());
        if (!_hadBom) return body;
        var withBom = new byte[body.Length + 3];
        withBom[0] = 0xEF; withBom[1] = 0xBB; withBom[2] = 0xBF;
        body.CopyTo(withBom, 3);
        return withBom;
    }

    public void Save(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, ToBytes());
        File.Move(tmp, path, overwrite: true);
        foreach (var e in Entries) e.OriginalValue = e.Value;
    }
}
