namespace SurabilityLauncher.Cli;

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

    private static readonly string[] HeadlessCommands =
    {
        "--sync", "--plan", "--install", "--toggle", "--check-log", "--import-r2", "--create-shortcut",
        "--version", "--help", "--publish-preview", "--list",
    };

    public bool IsHeadless => Command != null && HeadlessCommands.Contains(Command);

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
                    a.PlayProfile = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : Core.AppInfo.DefaultProfileName;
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
          --play [profil]                    Sync-check lalu main (dipakai shortcut "Main Surability")
          --sync <profil> [--yes]            Samakan profil dengan manifest (tanpa --yes hanya preview)
          --plan <profil>                    Tampilkan apa yang akan dilakukan Sync
          --install <file.zip|.dll> [--profile P]  Pasang plugin lokal
          --toggle <profil> <mod> on|off     Aktif/nonaktifkan mod
          --check-log <profil>               Ringkasan BepInEx/LogOutput.log
          --list <profil>                    Daftar mod di profil
          --import-r2 <folder|file.r2z> <profil>  Import profil r2modman
          --create-shortcut [profil]         Buat shortcut "Main <profil>" di desktop
          --publish-preview <profil>         (admin) Diff manifest dari profil, tanpa publish
          --version
        """;
}
