namespace SurabilityLauncher.Core.Admin;

/// <summary>
/// Publish without touching GitHub (<c>SURABILITY_PUBLISH_DRYRUN=1</c>, for tests on a real PC). It holds no HttpClient,
/// so it cannot make any request; every call is only recorded and logged.
/// </summary>
public sealed class DryRunGitHubClient : IGitHubClient
{
    public const string EnvVar = "SURABILITY_PUBLISH_DRYRUN";

    public static bool IsEnabled(Func<string, string?>? env = null) =>
        (env ?? Environment.GetEnvironmentVariable)(EnvVar) is "1" or "true" or "TRUE" or "True";

    public List<string> Calls { get; } = new();

    private void Record(string call)
    {
        lock (Calls) Calls.Add(call);
        AppLog.Info($"[dry-run publish] {call}");
    }

    public Task<string?> GetLoginAsync(CancellationToken ct)
    {
        Record("GetLogin");
        return Task.FromResult<string?>("dry-run");
    }

    public Task<string?> GetFileShaAsync(string path, string branch, CancellationToken ct)
    {
        Record($"GetFileSha {path}");
        return Task.FromResult<string?>(null);
    }

    public Task<string> PutFileAsync(string path, byte[] content, string message, string? sha, string branch, CancellationToken ct)
    {
        Record($"(skipped) PUT {path} ({content.Length} bytes)");
        return Task.FromResult("dryrun0");
    }

    public Task<GhRelease?> GetReleaseByTagAsync(string tag, CancellationToken ct)
    {
        Record($"GetReleaseByTag {tag}");
        return Task.FromResult<GhRelease?>(null);
    }

    public Task<GhRelease> CreateReleaseAsync(string tag, string name, string body, bool prerelease, string targetBranch, CancellationToken ct)
    {
        Record($"(skipped) POST release {tag}");
        return Task.FromResult(new GhRelease(0, tag, $"(dry-run) {AppInfo.RepoUrl}/releases/tag/{tag}", Array.Empty<GhAsset>()));
    }

    public Task DeleteAssetAsync(long assetId, CancellationToken ct)
    {
        Record($"(skipped) DELETE asset {assetId}");
        return Task.CompletedTask;
    }

    public Task UploadAssetAsync(GhRelease release, string name, byte[] data, CancellationToken ct)
    {
        Record($"(skipped) POST asset {name} ({data.Length} bytes)");
        return Task.CompletedTask;
    }
}
