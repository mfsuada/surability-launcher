using System.Text.Json.Nodes;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Util;

namespace SurabilityLauncher.Core.Updates;

public sealed record AppUpdate(string Version, string Url);

/// <summary>Checks GitHub for a newer launcher release (notification only, no auto-update).</summary>
public static class ReleaseChecker
{
    public static async Task<AppUpdate?> CheckAsync(string currentVersion, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            var json = JsonNode.Parse(await Http.Client.GetStringAsync(AppInfo.LatestReleaseApiUrl, cts.Token).ConfigureAwait(false));
            var tag = json?["tag_name"]?.GetValue<string>();
            var url = json?["html_url"]?.GetValue<string>();
            if (tag == null || url == null) return null;
            return IsNewer(tag, currentVersion) ? new AppUpdate(tag.TrimStart('v'), url) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            AppLog.Warn($"Release check failed: {ex.Message}");
            return null;
        }
    }

    public static bool IsNewer(string tag, string current)
    {
        var latest = tag.TrimStart('v');
        var cur = current.Split('-')[0];
        if (!SemVer.TryParse(latest, out _) || !SemVer.TryParse(cur, out _)) return false;
        return SemVer.Compare(latest, cur) > 0;
    }
}
