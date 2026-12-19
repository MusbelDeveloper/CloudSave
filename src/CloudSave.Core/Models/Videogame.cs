namespace CloudSave.Core.Models;

/// <summary>Cuándo se sincronizan las partidas de un juego.</summary>
public enum SyncMode
{
    /// <summary>El servicio en segundo plano las sube y descarga solo.</summary>
    Automatic = 0,
    /// <summary>
    /// Solo cuando lo pide el usuario. CloudSave avisa cuando cambia la fecha de las partidas
    /// (p. ej. una tarjeta de memoria que el emulador reescribe mientras juegas).
    /// </summary>
    Manual = 1,
}

/// <summary>Tabla "Videogames" (mismo esquema que la base de datos original).</summary>
public class Videogame
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Carpeta de instalación del juego.</summary>
    public string? Path { get; set; }
    /// <summary>Carpeta donde el juego guarda las partidas.</summary>
    public string? PathSave { get; set; }
    public DateTime Created { get; set; }
    public DateTime? Updated { get; set; }
    public DateTime? UploadDate { get; set; }
    public bool Upload { get; set; }

    /// <summary>
    /// Archivos del juego dentro de <see cref="PathSave"/> (patrones de SaveFilter), o null para
    /// toda la carpeta. Para carpetas de emulador con partidas de varios juegos.
    /// </summary>
    public string? FileFilter { get; set; }
    public SyncMode SyncMode { get; set; }
    /// <summary>Plataforma (id de emulators.json, p. ej. "ps2"), para la portada.</summary>
    public string? Platform { get; set; }

    /// <summary>Id (en la tabla GDrive) de la carpeta de Drive del juego.</summary>
    public long? FolderId { get; set; }
    public DriveFolder? Folder { get; set; }
}
