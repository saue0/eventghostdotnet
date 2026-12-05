using Avalonia;

namespace EventGhostDotNet.Ui.Avalonia;

internal static class Program
{
    /// <summary>Chemin de configuration passé en argument, sinon la configuration de l'utilisateur.</summary>
    internal static string? ConfigurationPath { get; private set; }

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized yet.
    [STAThread]
    public static void Main(string[] args)
    {
        ConfigurationPath = args.FirstOrDefault(argument => !argument.StartsWith('-'));
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by the visual designer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
