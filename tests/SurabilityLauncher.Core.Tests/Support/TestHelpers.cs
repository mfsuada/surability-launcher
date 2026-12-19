using System.IO.Compression;
using System.Text;
using SurabilityLauncher.Core.Profiles;

namespace SurabilityLauncher.Core.Tests.Support;

/// <summary>Temp directory that is removed on dispose.</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "surability-tests-" + Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string Combine(params string[] parts) => System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());

    public string Write(string relative, string content)
    {
        var p = Combine(relative.Split('/'));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    public string WriteBytes(string relative, byte[] content)
    {
        var p = Combine(relative.Split('/'));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, content);
        return p;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
        catch (IOException) { }
    }
}

public static class ZipBuilder
{
    /// <summary>Builds a zip in memory. Entry names are used verbatim (so backslashes and ../ survive).</summary>
    public static byte[] Build(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var e = zip.CreateEntry(name);
                using var s = e.Open();
                s.Write(Encoding.UTF8.GetBytes(content));
            }
        }
        return ms.ToArray();
    }

    public static string BuildFile(string path, params (string Name, string Content)[] entries)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Build(entries));
        return path;
    }

    public static string ManifestJson(string name, string version, params string[] deps) =>
        "{\"name\":\"" + name + "\",\"version_number\":\"" + version + "\",\"website_url\":\"\",\"description\":\"d\",\"dependencies\":[" +
        string.Join(",", deps.Select(d => "\"" + d + "\"")) + "]}";

    /// <summary>A minimal BepInExPack zip (wrapped in BepInExPack_Valheim/).</summary>
    public static byte[] BepInExPack(string version = "5.4.2360") => Build(
        ("manifest.json", ManifestJson("BepInExPack_Valheim", version)),
        ("BepInExPack_Valheim/BepInEx/core/BepInEx.Preloader.dll", "preloader"),
        ("BepInExPack_Valheim/winhttp.dll", "winhttp"),
        ("BepInExPack_Valheim/doorstop_config.ini", "ini"));

    public static Profile NewProfile(TempDir dir, string name = "p")
    {
        var p = new Profile(name, dir.Combine("profiles", name));
        p.EnsureCreated();
        return p;
    }
}
