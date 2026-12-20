using System.Runtime.InteropServices;
using Avalonia;
using SurabilityLauncher.Cli;
using SurabilityLauncher.Core.Cli;

namespace SurabilityLauncher;

internal static class Program
{
    public static CliArgs Args { get; private set; } = new();

    [STAThread]
    public static int Main(string[] args)
    {
        Args = CliArgs.Parse(args);
        if (Args.IsHeadless)
        {
            AttachParentConsole();
            return CliRunner.RunAsync(Args).GetAwaiter().GetResult();
        }
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    /// <summary>A WinExe has no console; reuse the parent's (cmd/PowerShell) unless stdout is already redirected.</summary>
    private static void AttachParentConsole()
    {
        if (!OperatingSystem.IsWindows() || Console.IsOutputRedirected) return;
        if (AttachConsole(-1))
        {
            var stdout = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
            Console.SetOut(stdout);
            Console.SetError(stdout);
            Console.WriteLine();
        }
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}
