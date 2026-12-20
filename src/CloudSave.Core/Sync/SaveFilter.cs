using System.Text;
using System.Text.RegularExpressions;
using CloudSave.Core.Localization;

namespace CloudSave.Core.Sync;

/// <summary>
/// Qué archivos de la carpeta de partidas pertenecen a un juego. Los emuladores guardan las
/// partidas de todos los juegos en la misma carpeta (saves de RetroArch, memcards de PCSX2…):
/// con un filtro, CloudSave solo sube, compara y restaura los archivos de ese juego, y nunca
/// borra los de los demás.
///
/// Patrones separados por ';', con rutas relativas a la carpeta y '/' como separador:
///   <c>*</c> cualquier texto sin '/', <c>?</c> un carácter, <c>**</c> cualquier texto (también '/').
/// Ejemplos: <c>Super Metroid (USA).*</c> · <c>Mcd001.ps2</c> · <c>ULUS10041*/**</c>
/// </summary>
public sealed class SaveFilter
{
    public const int MaxPatterns = 32;
    public const int MaxPatternLength = 260;

    private readonly Regex[] _patterns;

    private SaveFilter(string text, Regex[] patterns)
    {
        Text = text;
        _patterns = patterns;
    }

    /// <summary>Los patrones, normalizados (separados por ';').</summary>
    public string Text { get; }

    /// <summary>
    /// Filtro de <paramref name="text"/>, o null si está vacío (se sincroniza toda la carpeta).
    /// Lanza <see cref="ArgumentException"/> con un mensaje para el usuario si no es válido.
    /// </summary>
    public static SaveFilter? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Replace('\\', '/'))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (parts.Count == 0) return null;
        if (parts.Count > MaxPatterns)
            throw new ArgumentException(L.T($"Demasiados patrones de archivos (máximo {MaxPatterns})."));
        foreach (var p in parts)
            if (Problem(p) is { } problem)
                throw new ArgumentException(problem);
        return new SaveFilter(string.Join(';', parts), parts.Select(ToRegex).ToArray());
    }

    /// <summary>Motivo por el que el filtro no vale, o null si vale (o está vacío).</summary>
    public static string? Validate(string? text)
    {
        try
        {
            Parse(text);
            return null;
        }
        catch (ArgumentException e)
        {
            return e.Message;
        }
    }

    private static string? Problem(string pattern)
    {
        if (pattern.Length > MaxPatternLength)
            return L.T("Un patrón de archivos es demasiado largo.");
        // Siempre dentro de la carpeta de partidas: nada de rutas absolutas ni «..»
        if (pattern.StartsWith('/') || (pattern.Length >= 2 && pattern[1] == ':') ||
            pattern.Split('/').Any(s => s is ".." or "."))
            return L.T($"«{pattern}» tiene que ser una ruta dentro de la carpeta de partidas (sin «..» ni rutas absolutas).");
        if (pattern.Any(c => char.IsControl(c) || c is '<' or '>' or '|' or '"'))
            return L.T($"«{pattern}» tiene caracteres no válidos.");
        if (pattern.Split('/').Any(s => s.Length == 0))
            return L.T($"«{pattern}» tiene una carpeta vacía (dos «/» seguidas o una «/» al final).");
        return null;
    }

    private static Regex ToRegex(string pattern)
    {
        var sb = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
            {
                // «**/» también vale para cero carpetas: «a/**/b» coincide con «a/b»
                if (i + 2 < pattern.Length && pattern[i + 2] == '/')
                {
                    sb.Append("(?:.*/)?");
                    i += 2;
                }
                else
                {
                    sb.Append(".*");
                    i++;
                }
            }
            else if (c == '*') sb.Append("[^/]*");
            else if (c == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(c.ToString()));
        }
        sb.Append('$');
        // Sin distinguir mayúsculas: los emuladores no son coherentes (.SRM / .srm) y en
        // Windows y macOS son el mismo archivo
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(200));
    }

    /// <summary>¿Es del juego el archivo? <paramref name="relative"/> es relativa a la carpeta, con '/'.</summary>
    public bool Matches(string relative)
    {
        relative = relative.Replace('\\', '/');
        return _patterns.Any(p => p.IsMatch(relative));
    }

    /// <summary>Escapa un nombre de archivo para usarlo literalmente en un patrón.</summary>
    public static string Escape(string literal)
    {
        // No hay forma de escapar '*' ni '?': se sustituyen por '?' (cualquier carácter),
        // que sigue coincidiendo con el nombre original
        var sb = new StringBuilder(literal.Length);
        foreach (var c in literal)
            sb.Append(c is '*' or '?' or ';' ? '?' : c);
        return sb.ToString();
    }

    public override string ToString() => Text;
}
