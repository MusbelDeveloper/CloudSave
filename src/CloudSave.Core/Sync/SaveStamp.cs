using System.Globalization;

namespace CloudSave.Core.Sync;

/// <summary>
/// Sello barato de las partidas de un juego: número de archivos, tamaño total y fecha de
/// modificación más reciente. No lee el contenido (eso es la huella SHA-256 de SaveArchive),
/// así que se puede calcular a menudo para saber si un archivo de partida o una tarjeta de
/// memoria ha cambiado desde la última sincronización.
/// </summary>
public static class SaveStamp
{
    /// <summary>Sello de una carpeta sin partidas (o que no existe).</summary>
    public const string Empty = "0:0:0";

    public static string Compute(string directory, SaveFilter? filter = null)
    {
        long count = 0, bytes = 0, newest = 0;
        foreach (var (_, full) in SaveArchive.ListFiles(directory, filter))
        {
            try
            {
                var info = new FileInfo(full);
                count++;
                bytes += info.Length;
                newest = Math.Max(newest, info.LastWriteTimeUtc.Ticks);
            }
            catch (IOException) { /* borrado mientras se miraba */ }
            catch (UnauthorizedAccessException) { }
        }
        return string.Create(CultureInfo.InvariantCulture, $"{count}:{bytes}:{newest}");
    }

    /// <summary>Fecha de modificación más reciente que contiene un sello (null si no hay archivos).</summary>
    public static DateTime? NewestUtc(string? stamp)
    {
        var parts = stamp?.Split(':');
        if (parts is not { Length: 3 } || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
            ticks <= 0 || ticks > DateTime.MaxValue.Ticks)
            return null;
        return new DateTime(ticks, DateTimeKind.Utc);
    }
}
