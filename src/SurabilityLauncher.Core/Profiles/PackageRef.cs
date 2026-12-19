namespace SurabilityLauncher.Core.Profiles;

/// <summary>A Thunderstore package reference: <c>Author-Name</c> with an optional <c>-x.y.z</c> version.</summary>
public readonly record struct PackageRef(string Author, string Name, string? Version)
{
    public string Id => $"{Author}-{Name}";
    public string FullName => Version is null ? Id : $"{Id}-{Version}";

    public override string ToString() => FullName;

    /// <summary>Parses <c>Author-Name</c> or <c>Author-Name-1.2.3</c>. Thunderstore names never contain '-'.</summary>
    public static bool TryParse(string? text, out PackageRef result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split('-');
        if (parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0)
        {
            result = new PackageRef(parts[0], parts[1], null);
            return true;
        }
        if (parts.Length == 3 && parts[0].Length > 0 && parts[1].Length > 0 && SemVer.TryParse(parts[2], out _))
        {
            result = new PackageRef(parts[0], parts[1], parts[2]);
            return true;
        }
        return false;
    }

    public static PackageRef Parse(string text) =>
        TryParse(text, out var r) ? r : throw new FormatException($"Bukan nama paket Thunderstore: {text}");
}

/// <summary>Tiny numeric version comparer (Thunderstore uses Major.Minor.Patch).</summary>
public static class SemVer
{
    public static bool TryParse(string? text, out int[] parts)
    {
        parts = Array.Empty<int>();
        if (string.IsNullOrWhiteSpace(text)) return false;
        var segs = text.Split('.');
        var list = new int[segs.Length];
        for (var i = 0; i < segs.Length; i++)
            if (!int.TryParse(segs[i], out list[i]) || list[i] < 0) return false;
        parts = list;
        return true;
    }

    public static int Compare(string? a, string? b)
    {
        if (!TryParse(a, out var pa) | !TryParse(b, out var pb))
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ? 0 : string.Compare(a, b, StringComparison.OrdinalIgnoreCase) < 0 ? -1 : 1;
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var x = i < pa.Length ? pa[i] : 0;
            var y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }
}
