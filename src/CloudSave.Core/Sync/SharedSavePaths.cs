using System.Text.Json;
using System.Text.Json.Nodes;

namespace CloudSave.Core.Sync;

/// <summary>
/// Carpeta de partidas de un juego en cada sistema, guardada en la descripción de su carpeta
/// de Google Drive. Así, al añadir el juego en otro PC del mismo sistema, CloudSave puede
/// proponer la carpeta. La carpeta personal se guarda como ~ (Linux/macOS) o
/// %USERPROFILE% (Windows) para que valga aunque el usuario se llame distinto en cada PC.
/// </summary>
public static class SharedSavePaths
{
    private const string PathsKey = "savePaths";
    private const string FilterKey = "fileFilter";
    private const string PlatformKey = "platform";
    private const string ManualKey = "manual";

    /// <summary>Clave del sistema actual en el JSON.</summary>
    public static string CurrentOs =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";

    /// <summary>La ruta con la carpeta personal escrita de forma que valga en otro PC.</summary>
    public static string ToPortable(string path, string? home = null, bool? windows = null)
    {
        path = path.Trim();
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var isWindows = windows ?? OperatingSystem.IsWindows();
        if (string.IsNullOrEmpty(home)) return path;

        var comparison = isWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var seps = isWindows ? new[] { '\\', '/' } : new[] { '/' };
        home = home.TrimEnd(seps);
        if (!path.StartsWith(home, comparison)) return path;
        var rest = path[home.Length..];
        if (rest.Length > 0 && !seps.Contains(rest[0])) return path; // /home/ana2 no es /home/ana
        return (isWindows ? "%USERPROFILE%" : "~") + rest;
    }

    /// <summary>Ruta guardada para <paramref name="os"/> en la descripción, o null.</summary>
    public static string? Read(string? description, string? os = null)
    {
        var node = Parse(description);
        return node?[PathsKey]?[os ?? CurrentOs] is JsonValue v && v.TryGetValue<string>(out var path) && path.Length > 0
            ? path
            : null;
    }

    /// <summary>
    /// Descripción con la ruta de este sistema puesta (o cambiada). Se conservan las de los
    /// otros sistemas. Si la descripción no era nuestra (texto del usuario), se sustituye.
    /// </summary>
    public static string Write(string? description, string path, string? os = null)
    {
        var root = Parse(description) ?? new JsonObject();
        if (root[PathsKey] is not JsonObject paths)
            root[PathsKey] = paths = new JsonObject();
        paths[os ?? CurrentOs] = path;
        return root.ToJsonString();
    }

    /// <summary>
    /// Filtro de archivos, plataforma y modo manual guardados en la descripción. El filtro es
    /// igual en todos los sistemas (rutas relativas): otro PC lo necesita para no vaciar el
    /// resto de la carpeta del emulador al descargar.
    /// </summary>
    public static (string? FileFilter, string? Platform, bool Manual) ReadOptions(string? description)
    {
        var node = Parse(description);
        static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
        var manual = node?[ManualKey] is JsonValue m && m.TryGetValue<bool>(out var b) && b;
        return (Text(node?[FilterKey]), Text(node?[PlatformKey]), manual);
    }

    /// <summary>Descripción con el filtro, la plataforma y el modo puestos (o quitados si son null/false).</summary>
    public static string WriteOptions(string? description, string? fileFilter, string? platform, bool manual)
    {
        var root = Parse(description) ?? new JsonObject();
        void Set(string key, JsonNode? value)
        {
            if (value == null) root.Remove(key);
            else root[key] = value;
        }
        Set(FilterKey, string.IsNullOrEmpty(fileFilter) ? null : JsonValue.Create(fileFilter));
        Set(PlatformKey, string.IsNullOrEmpty(platform) ? null : JsonValue.Create(platform));
        Set(ManualKey, manual ? JsonValue.Create(true) : null);
        return root.ToJsonString();
    }

    private static JsonObject? Parse(string? description)
    {
        if (string.IsNullOrWhiteSpace(description) || !description.TrimStart().StartsWith('{')) return null;
        try
        {
            return JsonNode.Parse(description) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
