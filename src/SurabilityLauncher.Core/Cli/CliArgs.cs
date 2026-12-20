namespace SurabilityLauncher.Core.Cli;

/// <summary>Command-line flags. Headless commands print to stdout and <c>logs\launcher.log</c>; the rest open a window.</summary>
public sealed class CliArgs
{
    public string? Command { get; private set; }
    public List<string> Values { get; } = new();
    public string? Profile { get; private set; }
    public bool Yes { get; private set; }
    public string? Tab { get; private set; }
    public bool ShowSyncPreview { get; private set; }
    public bool ShowPublishPreview { get; private set; }
    public string? PlayProfile { get; private set; }
    public bool NoLaunch { get; private set; }
    public List<string> GuiInstall { get; } = new();
    public string? Select { get; private set; }
    /// <summary><c>--dir &lt;folder&gt;</c>: where <c>--create-shortcut</c> puts the .lnk (default: desktop).</summary>
    public string? Dir { get; private set; }

    private static readonly string[] HeadlessCommands =
    {
        "--sync", "--plan", "--install", "--toggle", "--check-log", "--import-r2", "--create-shortcut",
        "--version", "--help", "--publish-preview", "--list", "--check-updates",
    };

    public bool IsHeadless => Command != null && HeadlessCommands.Contains(Command);

    /// <summary>
    /// <c>--profile &lt;name&gt;</c> without a command: open the window with that profile selected (what the desktop
    /// shortcut does). With a command it only picks the profile that command works on.
    /// </summary>
    public string? GuiProfile => Command == null && PlayProfile == null ? Profile : null;

    public static CliArgs Parse(string[] args)
    {
        var a = new CliArgs();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--yes":
                case "-y":
                    a.Yes = true;
                    break;
                case "--profile":
                    if (i + 1 < args.Length) a.Profile = args[++i];
                    break;
                case "--tab":
                    if (i + 1 < args.Length) a.Tab = args[++i];
                    break;
                case "--show-sync-preview":
                    a.ShowSyncPreview = true;
                    break;
                case "--show-publish-preview":
                    a.ShowPublishPreview = true;
                    break;
                case "--dir":
                    if (i + 1 < args.Length) a.Dir = args[++i];
                    break;
                case "--select":
                    if (i + 1 < args.Length) a.Select = args[++i];
                    break;
                case "--gui-install":
                    if (i + 1 < args.Length) a.GuiInstall.Add(args[++i]);
                    break;
                case "--no-launch":
                    a.NoLaunch = true;
                    break;
                case "--play":
                    a.PlayProfile = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : AppInfo.DefaultProfileName;
                    break;
                default:
                    if (arg.StartsWith("--") && a.Command == null && HeadlessCommands.Contains(arg)) a.Command = arg;
                    else if (!arg.StartsWith("--")) a.Values.Add(arg);
                    break;
            }
        }
        return a;
    }

    public const string Help = """
        Surability Launcher — perintah baris:
          --profile <profil>                 Buka jendela dengan profil itu (dipakai shortcut "Main <profil>"),
                                             langsung cek update; main lewat tombol Main
          --play [profil]                    Langsung main: cek manifest, Sync bila perlu, lalu Valheim jalan
          --sync <profil> [--yes]            Samakan profil dengan manifest (tanpa --yes hanya preview)
          --plan <profil>                    Tampilkan apa yang akan dilakukan Sync
          --install <file.zip|.dll> [--profile P]  Pasang plugin lokal
          --toggle <profil> <mod> on|off     Aktif/nonaktifkan mod
          --check-log <profil>               Ringkasan BepInEx/LogOutput.log
          --list <profil>                    Daftar mod di profil
          --import-r2 <folder|file.r2z> <profil>  Import profil r2modman
          --create-shortcut [profil] [--dir F]  Buat shortcut "Main <profil>" di desktop (membuka launcher, bukan langsung main)
          --check-updates [profil]           Cek update (manifest, plugin, Thunderstore, launcher) tanpa cache
          --publish-preview <profil>         (admin) Diff manifest dari profil, tanpa publish
          --version
        """;
}
