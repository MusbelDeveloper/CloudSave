using Avalonia;
using Avalonia.Media;
using CloudSave.Core.Localization;
using CloudSave.Desktop.Services;
using CloudSave.Worker;

namespace CloudSave.Desktop;

internal static class Program
{
    /// <summary>
    ///   CloudSave                    interfaz
    ///   CloudSave --worker [--once]  servicio en segundo plano (ver WorkerHost)
    ///   CloudSave --stop-worker      para el servicio (lo usa el desinstalador de Windows)
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // Antes que nada: también el servicio en segundo plano escribe mensajes que se ven en la ventana
        L.Use(UiSettings.Load().Language);

        if (args.Contains("--stop-worker"))
            return WorkerHost.Stop() ? 0 : 1;
        if (args.Contains("--worker"))
            return WorkerHost.RunAsync(args).GetAwaiter().GetResult();

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // También lo usa el diseñador visual de Avalonia
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            // Inter no tiene caracteres japoneses: se buscan en la fuente japonesa del sistema
            .With(new FontManagerOptions
            {
                FontFallbacks =
                [
                    new FontFallback { FontFamily = new FontFamily("Hiragino Sans") },      // macOS
                    new FontFallback { FontFamily = new FontFamily("Yu Gothic UI") },       // Windows
                    new FontFallback { FontFamily = new FontFamily("Meiryo") },             // Windows antiguos
                    new FontFallback { FontFamily = new FontFamily("Noto Sans CJK JP") },   // Linux
                    new FontFallback { FontFamily = new FontFamily("Noto Sans JP") },
                ],
            })
            .LogToTrace();
}
