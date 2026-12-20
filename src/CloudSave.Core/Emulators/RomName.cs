using System.Text.RegularExpressions;

namespace CloudSave.Core.Emulators;

/// <summary>
/// Limpia el nombre de un archivo de partida o de ROM para mostrarlo y buscar su portada:
/// «Legend of Zelda, The - A Link to the Past (USA) [!].srm» → «The Legend of Zelda - A Link to the Past».
/// </summary>
public static partial class RomName
{
    [GeneratedRegex(@"\s*[\(\[][^\)\]]*[\)\]]", RegexOptions.CultureInvariant)]
    private static partial Regex Tags();

    [GeneratedRegex(@"^(?<name>.+?), (?<article>The|A|An|El|La|Los|Las|Le|Les|Der|Die|Das)(?<rest>(\s*[-:].*)?)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex TrailingArticle();

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    public static string Clean(string fileName, bool stripExtension = true)
    {
        var name = fileName.Trim();
        if (stripExtension)
        {
            // La extensión de la partida (.srm, .ps2…) y, si queda, la de la ROM (Juego.sfc.srm)
            var ext = Path.GetExtension(name);
            if (ext.Length is > 1 and <= 6 && !ext.Contains(' ')) name = name[..^ext.Length];
            ext = Path.GetExtension(name);
            if (LooksLikeRomExtension(ext)) name = name[..^ext.Length];
        }
        name = Tags().Replace(name, "");
        name = name.Replace('_', ' ').Trim();
        var m = TrailingArticle().Match(name);
        if (m.Success)
            name = $"{m.Groups["article"].Value} {m.Groups["name"].Value}{m.Groups["rest"].Value}";
        name = Spaces().Replace(name, " ").Trim(' ', '-', '.');
        return name.Length == 0 ? fileName : name;
    }

    private static bool LooksLikeRomExtension(string ext) =>
        ext.ToLowerInvariant() is ".sfc" or ".smc" or ".nes" or ".gb" or ".gbc" or ".gba" or ".n64" or ".z64" or ".v64"
            or ".nds" or ".md" or ".gen" or ".bin" or ".iso" or ".cue" or ".chd" or ".cso" or ".pbp";
}
