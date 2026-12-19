using SurabilityLauncher.Core.Profiles;

namespace SurabilityLauncher.Core.Install;

/// <summary>r2modman convention: a disabled mod has every file renamed to <c>&lt;file&gt;.old</c>.</summary>
public static class ModToggler
{
    public const string DisabledSuffix = ".old";

    public static int SetEnabled(Profile profile, ModEntry entry, bool enabled)
    {
        if (entry.Kind == ModKind.BepInEx) throw new InvalidOperationException("BepInExPack tidak bisa dinonaktifkan.");
        var count = 0;
        foreach (var folder in entry.Folders)
        {
            var dir = profile.Full(folder);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                var isOld = file.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase);
                if (enabled && isOld)
                {
                    var target = file[..^DisabledSuffix.Length];
                    if (File.Exists(target)) File.Delete(file); // a fresh copy already exists
                    else File.Move(file, target);
                    count++;
                }
                else if (!enabled && !isOld)
                {
                    File.Move(file, file + DisabledSuffix, overwrite: true);
                    count++;
                }
            }
        }
        entry.Enabled = enabled;
        return count;
    }

    /// <summary>True when every file in the folder carries the <c>.old</c> suffix (used by imports).</summary>
    public static bool LooksDisabled(string dir)
    {
        if (!Directory.Exists(dir)) return false;
        var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
        return files.Length > 0 && files.All(f => f.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase));
    }
}
