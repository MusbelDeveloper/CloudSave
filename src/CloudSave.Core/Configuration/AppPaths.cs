namespace CloudSave.Core.Configuration;

/// <summary>
/// Rutas de la aplicación, independientes del sistema operativo.
/// Linux:   ~/.config/CloudSave, ~/.local/share/CloudSave, ~/.cache/CloudSave
/// Windows: %APPDATA%\CloudSave, %LOCALAPPDATA%\CloudSave, %LOCALAPPDATA%\CloudSave\cache
/// macOS:   ~/Library/Application Support/CloudSave (configuración y datos: sus archivos no
///          coinciden de nombre), ~/.cache/CloudSave
/// </summary>
public static class AppPaths
{
    private const string AppName = "CloudSave";

    // Create: si la carpeta del sistema aún no existe (p. ej. ~/.local/share en un Linux
    // recién instalado), GetFolderPath devolvería "" y los datos acabarían en el directorio actual.
    private static string SystemFolder(Environment.SpecialFolder folder)
    {
        var path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.Create);
        if (string.IsNullOrEmpty(path))
            throw new InvalidOperationException($"No se encuentra la carpeta del sistema {folder}.");
        return path;
    }

    /// <summary>Configuración (appsettings.json) y token de Google. Solo para el usuario (700).</summary>
    public static string ConfigDir => Private.EnsureDirectoryOnly(Path.Combine(
        SystemFolder(Environment.SpecialFolder.ApplicationData), AppName));

    /// <summary>Datos persistentes (base de datos, copias locales de partidas). Solo para el usuario (700).</summary>
    public static string DataDir => Private.EnsureDirectoryOnly(Path.Combine(
        SystemFolder(Environment.SpecialFolder.LocalApplicationData), AppName));

    /// <summary>Caché descartable (portadas descargadas).</summary>
    public static string CacheDir
    {
        get
        {
            var xdgCache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            string baseDir;
            if (OperatingSystem.IsWindows())
                baseDir = Path.Combine(SystemFolder(Environment.SpecialFolder.LocalApplicationData), AppName, "cache");
            else if (!string.IsNullOrEmpty(xdgCache))
                baseDir = Path.Combine(xdgCache, AppName);
            else
                baseDir = Path.Combine(SystemFolder(Environment.SpecialFolder.UserProfile), ".cache", AppName);
            return Ensure(baseDir);
        }
    }

    public static string DatabaseFile => Path.Combine(DataDir, "CloudSave.db");
    public static string SettingsFile => Path.Combine(ConfigDir, "appsettings.json");
    /// <summary>Token de la sesión de Google: solo lo puede leer el usuario (700).</summary>
    public static string GoogleTokenDir => Private.EnsureDirectory(Path.Combine(ConfigDir, "google-token"));
    /// <summary>Cuenta de Google a la que pertenecen las carpetas de Drive de la base de datos.</summary>
    public static string AccountFile => Path.Combine(DataDir, "drive-account.json");
    public static string CoverCacheDir => Ensure(Path.Combine(CacheDir, "covers"));

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}
