namespace SurabilityLauncher.Core.Updates;

/// <summary>
/// Lenient version comparer for update notifications: accepts <c>1.2.3</c>, <c>v1.2</c>, <c>1.2.3-beta.1</c>,
/// <c>1.2.3+build</c>. A pre-release sorts below its release. Anything else is "not a version".
/// </summary>
public static class LooseVersion
{
    private sealed record Parsed(int[] Core, string[]? Pre);

    /// <summary>Returns &lt;0, 0, &gt;0, or null when either side is not a recognisable version.</summary>
    public static int? Compare(string? a, string? b)
    {
        if (!TryParse(a, out var pa) || !TryParse(b, out var pb)) return null;
        for (var i = 0; i < Math.Max(pa.Core.Length, pb.Core.Length); i++)
        {
            var x = i < pa.Core.Length ? pa.Core[i] : 0;
            var y = i < pb.Core.Length ? pb.Core[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        if (pa.Pre == null || pb.Pre == null) return (pa.Pre == null ? 1 : 0) - (pb.Pre == null ? 1 : 0);
        for (var i = 0; i < Math.Min(pa.Pre.Length, pb.Pre.Length); i++)
        {
            var c = ComparePreId(pa.Pre[i], pb.Pre[i]);
            if (c != 0) return c;
        }
        return pa.Pre.Length.CompareTo(pb.Pre.Length);
    }

    /// <summary>True only when both are versions and <paramref name="latest"/> is strictly newer.</summary>
    public static bool IsNewer(string? latest, string? current) => Compare(latest, current) > 0;

    private static int ComparePreId(string x, string y)
    {
        var xn = int.TryParse(x, out var xi);
        var yn = int.TryParse(y, out var yi);
        if (xn && yn) return xi.CompareTo(yi);
        if (xn != yn) return xn ? -1 : 1; // numeric identifiers sort before alphanumeric ones (semver)
        return Math.Sign(string.Compare(x, y, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryParse(string? text, out Parsed result)
    {
        result = new Parsed(Array.Empty<int>(), null);
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        var plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        string[]? pre = null;
        var dash = s.IndexOf('-');
        if (dash >= 0)
        {
            pre = s[(dash + 1)..].Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (pre.Length == 0) return false;
            s = s[..dash];
        }
        var segs = s.Split('.');
        if (segs.Length is < 1 or > 4) return false;
        var core = new int[segs.Length];
        for (var i = 0; i < segs.Length; i++)
            if (!int.TryParse(segs[i], System.Globalization.NumberStyles.None, null, out core[i])) return false;
        result = new Parsed(core, pre);
        return true;
    }
}
