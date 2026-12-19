using System.Security.Cryptography;

namespace SurabilityLauncher.Core.Util;

public static class FileUtil
{
    public static void WriteAllTextAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    public static string Sha256OfFile(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    public static bool IsSha256Hex(string? s) =>
        s is { Length: 64 } && s.All(Uri.IsHexDigit);

    public static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    /// <summary>
    /// Resolves <paramref name="relative"/> under <paramref name="root"/> and refuses anything that would escape it (zip-slip).
    /// </summary>
    public static string SafeCombine(string root, string relative)
    {
        var rootFull = Path.GetFullPath(root);
        var rootWithSep = rootFull.EndsWith(Path.DirectorySeparatorChar) ? rootFull : rootFull + Path.DirectorySeparatorChar;
        var normalized = relative.Replace('\\', '/');
        if (normalized.StartsWith('/') || Path.IsPathRooted(normalized) || normalized.Contains(':') ||
            normalized.Split('/').Any(seg => seg is "." or ".." || (seg.Length > 0 && (seg.TrimEnd('.', ' ').Length == 0 || seg.EndsWith(' ')))))
            throw new InvalidDataException($"Path tidak aman: {relative}");
        var full = Path.GetFullPath(Path.Combine(rootFull, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Path keluar dari folder profil: {relative}");
        return full;
    }

    public static void DeleteDirectoryIfExists(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, recursive: true);
    }

    public static long DirectorySize(string dir) =>
        Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length)
            : 0;

    /// <summary>Recursive copy with a byte-progress callback. Existing files are overwritten.</summary>
    public static void CopyDirectory(string source, string dest, Action<long>? onBytes = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(dest);
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dest, Path.GetRelativePath(source, dir)));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(dest, Path.GetRelativePath(source, file));
            File.Copy(file, target, overwrite: true);
            onBytes?.Invoke(new FileInfo(file).Length);
        }
    }
}
