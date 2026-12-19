using System.IO.Compression;
using System.Text;
using SurabilityLauncher.Core.Util;

namespace SurabilityLauncher.Core.Install;

/// <summary>Thunderstore <c>manifest.json</c> inside a package zip.</summary>
public sealed class PackageManifest
{
    public string? Name { get; set; }
    public string? VersionNumber { get; set; }
    public string? WebsiteUrl { get; set; }
    public string? Description { get; set; }
    public List<string> Dependencies { get; set; } = new();

    public static PackageManifest? FromZip(ZipArchive zip)
    {
        var entry = zip.Entries.FirstOrDefault(e =>
            ZipLayout.NormalizeEntry(e.FullName).Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
            ?? zip.Entries.FirstOrDefault(e =>
            {
                var n = ZipLayout.NormalizeEntry(e.FullName);
                return n.Count(c => c == '/') == 1 && n.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase);
            });
        if (entry == null) return null;
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        try
        {
            return JsonUtil.DeserializeTolerant<PackageManifest>(reader.ReadToEnd());
        }
        catch (System.Text.Json.JsonException ex)
        {
            AppLog.Warn($"manifest.json unreadable: {ex.Message}");
            return null;
        }
    }
}
