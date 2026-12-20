using SurabilityLauncher.Core.Profiles;

namespace SurabilityLauncher.Core.Updates;

/// <summary>Release tag comparison for the launcher's own update banner (fetching lives in <see cref="UpdateCheckService"/>).</summary>
public static class ReleaseChecker
{
    public static bool IsNewer(string tag, string current)
    {
        var latest = tag.TrimStart('v');
        var cur = current.Split('-')[0];
        if (!SemVer.TryParse(latest, out _) || !SemVer.TryParse(cur, out _)) return false;
        return SemVer.Compare(latest, cur) > 0;
    }
}
