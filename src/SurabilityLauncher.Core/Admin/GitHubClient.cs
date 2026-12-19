using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using SurabilityLauncher.Core.Util;

namespace SurabilityLauncher.Core.Admin;

public sealed record GhAsset(long Id, string Name);

public sealed record GhRelease(long Id, string TagName, string HtmlUrl, IReadOnlyList<GhAsset> Assets);

/// <summary>The few GitHub REST calls the admin publisher needs. Mocked in tests.</summary>
public interface IGitHubClient
{
    Task<string?> GetLoginAsync(CancellationToken ct);
    /// <summary>Blob sha of a file on a branch, or null when it doesn't exist.</summary>
    Task<string?> GetFileShaAsync(string path, string branch, CancellationToken ct);
    /// <summary>Creates/updates a file; returns the commit sha.</summary>
    Task<string> PutFileAsync(string path, byte[] content, string message, string? sha, string branch, CancellationToken ct);
    Task<GhRelease?> GetReleaseByTagAsync(string tag, CancellationToken ct);
    Task<GhRelease> CreateReleaseAsync(string tag, string name, string body, bool prerelease, string targetBranch, CancellationToken ct);
    Task DeleteAssetAsync(long assetId, CancellationToken ct);
    Task UploadAssetAsync(GhRelease release, string name, byte[] data, CancellationToken ct);
}

/// <summary>GitHub REST client authenticated with the admin's token. The token is never logged.</summary>
public sealed class GitHubClient : IGitHubClient, IDisposable
{
    private readonly HttpClient _http;
    private readonly string _repo;

    public GitHubClient(string token, string owner = AppInfo.RepoOwner, string repo = AppInfo.RepoName)
    {
        _repo = $"{owner}/{repo}";
        _http = Http.Create(TimeSpan.FromMinutes(5));
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _http.DefaultRequestHeaders.Accept.Clear();
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    public void Dispose() => _http.Dispose();

    private static async Task<JsonNode?> ReadJson(HttpResponseMessage resp, CancellationToken ct)
    {
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            string? message = null;
            try { message = JsonNode.Parse(text)?["message"]?.GetValue<string>(); } catch (JsonException) { }
            throw new HttpRequestException($"GitHub {(int)resp.StatusCode}: {message ?? resp.ReasonPhrase}", null, resp.StatusCode);
        }
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }

    public async Task<string?> GetLoginAsync(CancellationToken ct)
    {
        using var resp = await _http.GetAsync("https://api.github.com/user", ct).ConfigureAwait(false);
        return (await ReadJson(resp, ct).ConfigureAwait(false))?["login"]?.GetValue<string>();
    }

    public async Task<string?> GetFileShaAsync(string path, string branch, CancellationToken ct)
    {
        using var resp = await _http.GetAsync($"https://api.github.com/repos/{_repo}/contents/{Uri.EscapeDataString(path).Replace("%2F", "/")}?ref={branch}", ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        return (await ReadJson(resp, ct).ConfigureAwait(false))?["sha"]?.GetValue<string>();
    }

    public async Task<string> PutFileAsync(string path, byte[] content, string message, string? sha, string branch, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["message"] = message,
            ["content"] = Convert.ToBase64String(content),
            ["branch"] = branch,
        };
        if (sha != null) body["sha"] = sha;
        using var resp = await _http.PutAsync($"https://api.github.com/repos/{_repo}/contents/{Uri.EscapeDataString(path).Replace("%2F", "/")}",
            JsonContent.Create(body), ct).ConfigureAwait(false);
        var json = await ReadJson(resp, ct).ConfigureAwait(false);
        return json?["commit"]?["sha"]?.GetValue<string>() ?? "";
    }

    private static GhRelease ToRelease(JsonNode n) => new(
        n["id"]!.GetValue<long>(),
        n["tag_name"]!.GetValue<string>(),
        n["html_url"]!.GetValue<string>(),
        (n["assets"] as JsonArray ?? new JsonArray())
            .Select(a => new GhAsset(a!["id"]!.GetValue<long>(), a["name"]!.GetValue<string>())).ToList());

    public async Task<GhRelease?> GetReleaseByTagAsync(string tag, CancellationToken ct)
    {
        using var resp = await _http.GetAsync($"https://api.github.com/repos/{_repo}/releases/tags/{Uri.EscapeDataString(tag)}", ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        var json = await ReadJson(resp, ct).ConfigureAwait(false);
        return json == null ? null : ToRelease(json);
    }

    public async Task<GhRelease> CreateReleaseAsync(string tag, string name, string body, bool prerelease, string targetBranch, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["tag_name"] = tag,
            ["target_commitish"] = targetBranch,
            ["name"] = name,
            ["body"] = body,
            ["prerelease"] = prerelease,
            ["make_latest"] = "false",
        };
        using var resp = await _http.PostAsync($"https://api.github.com/repos/{_repo}/releases", JsonContent.Create(payload), ct).ConfigureAwait(false);
        return ToRelease((await ReadJson(resp, ct).ConfigureAwait(false))!);
    }

    public async Task DeleteAssetAsync(long assetId, CancellationToken ct)
    {
        using var resp = await _http.DeleteAsync($"https://api.github.com/repos/{_repo}/releases/assets/{assetId}", ct).ConfigureAwait(false);
        await ReadJson(resp, ct).ConfigureAwait(false);
    }

    public async Task UploadAssetAsync(GhRelease release, string name, byte[] data, CancellationToken ct)
    {
        using var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        using var resp = await _http.PostAsync(
            $"https://uploads.github.com/repos/{_repo}/releases/{release.Id}/assets?name={Uri.EscapeDataString(name)}", content, ct).ConfigureAwait(false);
        await ReadJson(resp, ct).ConfigureAwait(false);
    }
}
