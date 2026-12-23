using SurabilityLauncher.Core;
using SurabilityLauncher.Core.Admin;
using SurabilityLauncher.Core.Manifest;
using SurabilityLauncher.Core.Profiles;
using SurabilityLauncher.Core.Services;

namespace SurabilityLauncher.Services;

/// <summary>Glue between the admin UI and <see cref="ManifestPublisher"/>: token handling and live plugin zips.</summary>
public sealed class AdminPublishService
{
    private readonly LauncherService _svc;

    public AdminPublishService(LauncherService svc) => _svc = svc;

    public string? ReadToken() => _svc.Platform.Credentials.Read(AppInfo.CredentialTarget);

    public void SaveToken(string token) => _svc.Platform.Credentials.Write(AppInfo.CredentialTarget, AppInfo.RepoOwner, token.Trim());

    public void DeleteToken() => _svc.Platform.Credentials.Delete(AppInfo.CredentialTarget);

    /// <summary>Token from the GitHub CLI if <c>gh</c> is installed and logged in.</summary>
    public string? TokenFromGh() => _svc.Platform.RunAndCapture("gh", "auth token", TimeSpan.FromSeconds(15));

    public async Task<string?> CheckLoginAsync(string token, CancellationToken ct)
    {
        using var gh = new GitHubClient(token);
        return await gh.GetLoginAsync(ct);
    }

    public async Task<PublishPlan> PreparePublishAsync(Profile profile, SyncManifest live, Func<ModEntry, string?> askVersion, CancellationToken ct)
    {
        var state = profile.LoadState();
        var liveZips = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in live.Plugins)
        {
            try
            {
                var cache = Path.Combine(_svc.Paths.PluginCacheDir, Path.GetFileName(new Uri(p.Url).AbsolutePath));
                var file = await _svc.Fetcher.FetchAsync(p.Url, p.Sha256, cache, null, ct);
                liveZips[p.Name] = await File.ReadAllBytesAsync(file, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException)
            {
                AppLog.Warn($"Live plugin zip {p.Name} unavailable: {ex.Message}");
            }
        }
        var candidate = ManifestPublisher.BuildCandidate(profile, state, live, liveZips, askVersion, DateTimeOffset.Now);
        return ManifestPublisher.Plan(live, candidate);
    }

    /// <summary><c>SURABILITY_PUBLISH_DRYRUN=1</c>: publish goes through <see cref="DryRunGitHubClient"/>, nothing reaches GitHub.</summary>
    public static bool DryRun => DryRunGitHubClient.IsEnabled();

    public async Task<PublishResult> PublishAsync(PublishPlan plan, IProgress<string>? progress, CancellationToken ct)
    {
        if (DryRun)
        {
            var fake = new DryRunGitHubClient();
            var r = await ManifestPublisher.ExecuteAsync(plan, fake, progress, ct);
            return r with { DryRun = true };
        }
        var token = ReadToken() ?? throw new InvalidOperationException("Token GitHub belum diisi (Pengaturan → Mode admin).");
        using var gh = new GitHubClient(token);
        return await ManifestPublisher.ExecuteAsync(plan, gh, progress, ct);
    }
}
