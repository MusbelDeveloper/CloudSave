using System.Buffers.Binary;
using System.Text;

namespace CloudSave.Core.Emulators;

/// <summary>
/// Lee el título de un PARAM.SFO (partidas de PSP, PS3, PS Vita y PS4). Formato:
/// cabecera de 20 bytes («\0PSF», versión, tabla de claves, tabla de datos, nº de entradas)
/// y una entrada de 16 bytes por clave. Lee como mucho 64 KB y comprueba cada desplazamiento:
/// un archivo dañado o malicioso solo hace que no haya título.
/// </summary>
public static class ParamSfo
{
    public const int MaxBytes = 64 * 1024;

    /// <summary>Claves en orden de preferencia: el título del juego antes que el de la partida.</summary>
    private static readonly string[] TitleKeys = ["TITLE", "SAVEDATA_TITLE", "MAINTITLE", "SUB_TITLE"];

    public static string? ReadTitle(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length is < 20 or > MaxBytes) return null;
            return ReadTitle(File.ReadAllBytes(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static string? ReadTitle(ReadOnlySpan<byte> data)
    {
        var values = Read(data);
        foreach (var key in TitleKeys)
            if (values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v))
                return Clean(v);
        return null;
    }

    /// <summary>Claves de texto del archivo (las numéricas se ignoran).</summary>
    public static Dictionary<string, string> Read(ReadOnlySpan<byte> data)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (data.Length < 20 || data.Length > MaxBytes || !data[..4].SequenceEqual("\0PSF"u8)) return result;

        var keyTable = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        var dataTable = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
        if (count > 256 || keyTable >= data.Length || dataTable >= data.Length || 20 + count * 16 > data.Length)
            return result;

        for (var i = 0; i < count; i++)
        {
            var entry = data.Slice(20 + i * 16, 16);
            var keyOffset = BinaryPrimitives.ReadUInt16LittleEndian(entry);
            var format = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            var dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);

            long keyStart = keyTable + keyOffset;
            long valueStart = (long)dataTable + dataOffset;
            if (keyStart >= data.Length || valueStart > data.Length || length > data.Length - valueStart) continue;

            var keyBytes = data[(int)keyStart..];
            var end = keyBytes.IndexOf((byte)0);
            if (end <= 0 || end > 64) continue;
            var key = Encoding.ASCII.GetString(keyBytes[..end]);

            // 0x0204: UTF-8 terminado en cero; 0x0004: UTF-8 sin terminar
            if (format is not (0x0204 or 0x0004)) continue;
            var value = data.Slice((int)valueStart, (int)length);
            var zero = value.IndexOf((byte)0);
            if (zero >= 0) value = value[..zero];
            result[key] = Encoding.UTF8.GetString(value);
        }
        return result;
    }

    private static string Clean(string s)
    {
        // Los títulos traen a veces saltos de línea o símbolos ™/®
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            sb.Append(char.IsControl(c) ? ' ' : c);
        return string.Join(' ', sb.ToString().Replace("™", "").Replace("®", "")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
