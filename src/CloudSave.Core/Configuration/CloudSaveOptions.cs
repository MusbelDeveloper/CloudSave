using Microsoft.Extensions.Configuration;

namespace CloudSave.Core.Configuration;

public sealed class GoogleOptions
{
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    /// <summary>Nombre de la carpeta raíz que se crea en Google Drive.</summary>
    public string RootFolderName { get; set; } = "CloudSave";

    public bool IsConfigured => ClientId.Length > 0 && ClientSecret.Length > 0;

    /// <summary>De dónde salen las claves (no se lee del JSON: lo calcula Load).</summary>
    public KeySource Source { get; internal set; }
}

public sealed class IgdbOptions
{
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";

    public bool IsConfigured => ClientId.Length > 0 && ClientSecret.Length > 0;

    /// <summary>De dónde salen las claves (no se lee del JSON: lo calcula Load).</summary>
    public KeySource Source { get; internal set; }
}

/// <summary>Origen de las claves de una API.</summary>
public enum KeySource
{
    /// <summary>No hay claves.</summary>
    None,
    /// <summary>Las que vienen con CloudSave (cifradas dentro del programa, ver BundledKeys).</summary>
    Bundled,
    /// <summary>Las del usuario (Ajustes → «Usar mis propias claves»).</summary>
    User,
    /// <summary>Variables de entorno CLOUDSAVE_…</summary>
    Environment,
}

public sealed class SyncOptions
{
    /// <summary>Copias que se guardan en la nube por juego (las más antiguas se borran).</summary>
    public int KeepVersions { get; set; } = 5;
    /// <summary>Copias locales que se hacen antes de sobrescribir partidas al descargar.</summary>
    public int KeepLocalBackups { get; set; } = 5;
}

public sealed class WorkerOptions
{
    /// <summary>Cada cuántos minutos se revisan todos los juegos (cambios hechos desde otros equipos).</summary>
    public int IntervalMinutes { get; set; } = 15;
    /// <summary>Segundos sin cambios en las partidas antes de subirlas (evita subir a mitad de un guardado).</summary>
    public int QuietSeconds { get; set; } = 60;
}

public sealed class EmulatorOptions
{
    /// <summary>
    /// Archivo de emuladores del usuario. Vacío: emulators.json en la carpeta de configuración.
    /// Se puede apuntar a un archivo de un repositorio propio (CLOUDSAVE_Emulators__ConfigFile).
    /// </summary>
    public string ConfigFile { get; set; } = "";
}

public sealed class BacklogOptions
{
    /// <summary>Archivo del backlog. Vacío: backlog.json en la carpeta de configuración.</summary>
    public string File { get; set; } = "";
}

/// <summary>
/// Configuración de la aplicación. Se lee, por orden de prioridad (el último gana):
///  1. Las claves con las que se distribuye CloudSave, cifradas dentro del programa (BundledKeys)
///  2. appsettings.json en la carpeta de configuración del usuario (AppPaths.SettingsFile):
///     sus propias claves, si las ha puesto en Ajustes (ver UserKeys)
///  3. Variables de entorno con prefijo CLOUDSAVE_ (p. ej. CLOUDSAVE_Google__ClientId)
/// Las claves nunca deben estar en el código fuente ni en git.
/// </summary>
public sealed class CloudSaveOptions
{
    public GoogleOptions Google { get; set; } = new();
    public IgdbOptions Igdb { get; set; } = new();
    public SyncOptions Sync { get; set; } = new();
    public WorkerOptions Worker { get; set; } = new();
    public EmulatorOptions Emulators { get; set; } = new();
    public BacklogOptions Backlog { get; set; } = new();

    public static CloudSaveOptions Load()
    {
        var builder = new ConfigurationBuilder();
        using var bundledJson = BundledKeys.OpenJson();
        if (bundledJson != null) builder.AddJsonStream(bundledJson);
        var config = builder
            .AddJsonFile(AppPaths.SettingsFile, optional: true)
            .AddEnvironmentVariables("CLOUDSAVE_")
            .Build();

        var options = new CloudSaveOptions();
        config.Bind(options);

        // Una clave vacía en el archivo del usuario (p. ej. copiado de la plantilla) no
        // debe tapar las que vienen con CloudSave
        if (!options.Google.IsConfigured || !options.Igdb.IsConfigured)
        {
            if (!options.Google.IsConfigured && BundledKeys.Google is { } g)
                (options.Google.ClientId, options.Google.ClientSecret) = (g.ClientId, g.ClientSecret);
            if (!options.Igdb.IsConfigured && BundledKeys.Igdb is { } i)
                (options.Igdb.ClientId, options.Igdb.ClientSecret) = (i.ClientId, i.ClientSecret);
        }

        var user = UserKeys.Read();
        options.Google.Source = SourceOf("Google", options.Google.IsConfigured, user.Google != null);
        options.Igdb.Source = SourceOf("Igdb", options.Igdb.IsConfigured, user.Igdb != null);
        return options;
    }

    private static KeySource SourceOf(string section, bool configured, bool userHasKeys)
    {
        if (!configured) return KeySource.None;
        if (Environment.GetEnvironmentVariable($"CLOUDSAVE_{section}__ClientId") != null) return KeySource.Environment;
        return userHasKeys ? KeySource.User : KeySource.Bundled;
    }

    /// <summary>
    /// Vuelve a leer la configuración sobre los objetos actuales, para que los servicios
    /// que ya los tienen (Drive, portadas…) vean las claves nuevas sin reiniciar.
    /// </summary>
    public void Reload()
    {
        var fresh = Load();
        Google.ClientId = fresh.Google.ClientId;
        Google.ClientSecret = fresh.Google.ClientSecret;
        Google.RootFolderName = fresh.Google.RootFolderName;
        Google.Source = fresh.Google.Source;
        Igdb.ClientId = fresh.Igdb.ClientId;
        Igdb.ClientSecret = fresh.Igdb.ClientSecret;
        Igdb.Source = fresh.Igdb.Source;
        Sync.KeepVersions = fresh.Sync.KeepVersions;
        Sync.KeepLocalBackups = fresh.Sync.KeepLocalBackups;
        Worker.IntervalMinutes = fresh.Worker.IntervalMinutes;
        Worker.QuietSeconds = fresh.Worker.QuietSeconds;
        Emulators.ConfigFile = fresh.Emulators.ConfigFile;
        Backlog.File = fresh.Backlog.File;
    }
}
