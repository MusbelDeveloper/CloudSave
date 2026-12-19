using System.Globalization;

namespace CloudSave.Core.Emulators;

/// <summary>Tiempo jugado a un juego según el emulador.</summary>
public sealed record Playtime(string Serial, TimeSpan Total, DateTime? LastPlayedUtc);

/// <summary>
/// Lee playtime.dat de PCSX2 y DuckStation: una línea por juego con
/// <c>SERIE  SEGUNDOS_TOTALES  ÚLTIMA_VEZ_UNIX</c> separados por espacios.
/// </summary>
public static class PlaytimeReader
{
    public const long MaxBytes = 4 * 1024 * 1024;

    public static IReadOnlyDictionary<string, Playtime> Read(string file)
    {
        var result = new Dictionary<string, Playtime>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length > MaxBytes) return result;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            return Parse(reader.ReadToEnd());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return result;
        }
    }

    public static Dictionary<string, Playtime> Parse(string text)
    {
        var result = new Dictionary<string, Playtime>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[0].Length > 64) continue;
            if (!ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
                seconds > 100UL * 365 * 24 * 3600) continue;
            DateTime? last = null;
            if (parts.Length >= 3 && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var unix) &&
                unix is > 0 and < 32503680000)
                last = DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
            result[parts[0]] = new Playtime(parts[0], TimeSpan.FromSeconds(seconds), last);
        }
        return result;
    }

    /// <summary>Tiempo de cada juego en todos los emuladores del catálogo que lo apuntan (en este PC).</summary>
    public static IReadOnlyDictionary<string, Playtime> ReadAll(EmulatorCatalog catalog)
    {
        var all = new Dictionary<string, Playtime>(StringComparer.OrdinalIgnoreCase);
        foreach (var emulator in catalog.Emulators)
        {
            if (emulator.Playtime == null) continue;
            foreach (var file in ExistingFiles(emulator.Playtime.Paths.ForCurrentOs()))
                foreach (var (serial, time) in Read(file))
                    if (!all.TryGetValue(serial, out var prev) || time.Total > prev.Total)
                        all[serial] = time;
        }
        return all;
    }

    private static IEnumerable<string> ExistingFiles(IEnumerable<string> configured)
    {
        foreach (var raw in configured)
        {
            var path = Sync.SaveSyncService.ExpandPath(raw);
            if (path.Contains('%') || !Path.IsPathFullyQualified(path)) continue;
            if (File.Exists(path)) yield return path;
        }
    }
}
