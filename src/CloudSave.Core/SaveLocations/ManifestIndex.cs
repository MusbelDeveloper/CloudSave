using System.Globalization;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace CloudSave.Core.SaveLocations;

/// <summary>Ruta de partidas de un juego según el manifiesto, con los sistemas en los que aplica.</summary>
public sealed class ManifestFile
{
    public string Path { get; set; } = "";
    public bool Windows { get; set; }
    public bool Linux { get; set; }
    public bool Mac { get; set; }
}

public sealed class ManifestGame
{
    public string Name { get; set; } = "";
    public long? SteamId { get; set; }
    /// <summary>Tiendas en cuya nube ya se guardan las partidas (steam, gog, epic…).</summary>
    public List<string> Cloud { get; set; } = new();
    public List<ManifestFile> Files { get; set; } = new();
}

/// <summary>
/// Resumen del manifiesto de Ludusavi (https://github.com/mtkennerly/ludusavi-manifest,
/// datos de PCGamingWiki): solo lo que CloudSave usa para proponer la carpeta de partidas.
/// </summary>
public sealed class ManifestIndex
{
    /// <summary>Juegos por nombre normalizado (ver <see cref="Key"/>).</summary>
    public Dictionary<string, ManifestGame> Games { get; set; } = new();
    /// <summary>Nombre normalizado de un alias → nombre normalizado del juego.</summary>
    public Dictionary<string, string> Aliases { get; set; } = new();

    public ManifestGame? Find(string name)
    {
        var key = Key(name);
        if (key.Length == 0) return null;
        if (Games.TryGetValue(key, out var game)) return game;
        return Aliases.TryGetValue(key, out var target) && Games.TryGetValue(target, out game) ? game : null;
    }

    /// <summary>
    /// Nombre para comparar: sin tildes, mayúsculas, signos ni espacios ("Baldur's Gate 3" y
    /// "baldurs gate 3" son el mismo juego).
    /// </summary>
    public static string Key(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    /// <summary>Lee el manifiesto en YAML sin cargarlo entero en memoria.</summary>
    public static ManifestIndex Parse(TextReader yaml)
    {
        var index = new ManifestIndex();
        var parser = new Parser(yaml);
        parser.Consume<StreamStart>();
        if (parser.TryConsume<StreamEnd>(out _)) return index;
        parser.Consume<DocumentStart>();
        parser.Consume<MappingStart>();
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var name = parser.Consume<Scalar>().Value;
            ParseGame(parser, name, index);
        }
        return index;
    }

    private static void ParseGame(IParser parser, string name, ManifestIndex index)
    {
        if (!parser.TryConsume<MappingStart>(out _))
        {
            parser.SkipThisAndNestedEvents();
            return;
        }
        var game = new ManifestGame { Name = name };
        string? alias = null;
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            switch (parser.Consume<Scalar>().Value)
            {
                case "files": ParseFiles(parser, game); break;
                case "steam": game.SteamId = ParseSteamId(parser); break;
                case "cloud": game.Cloud = ParseCloud(parser); break;
                case "alias" when parser.TryConsume<Scalar>(out var a): alias = a.Value; break;
                default: parser.SkipThisAndNestedEvents(); break;
            }
        }

        var key = Key(name);
        if (key.Length == 0) return;
        if (alias != null)
            index.Aliases.TryAdd(key, Key(alias));
        else if (game.Files.Count > 0 || game.Cloud.Count > 0)
            index.Games.TryAdd(key, game);
    }

    private static void ParseFiles(IParser parser, ManifestGame game)
    {
        if (!parser.TryConsume<MappingStart>(out _))
        {
            parser.SkipThisAndNestedEvents();
            return;
        }
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var path = parser.Consume<Scalar>().Value;
            var tags = new List<string>();
            var oses = new List<string?>(); // una entrada por condición «when» (null = cualquier sistema)

            if (parser.TryConsume<MappingStart>(out _))
            {
                while (!parser.TryConsume<MappingEnd>(out _))
                {
                    switch (parser.Consume<Scalar>().Value)
                    {
                        case "tags": tags = ParseStrings(parser); break;
                        case "when": oses = ParseWhenOses(parser); break;
                        default: parser.SkipThisAndNestedEvents(); break;
                    }
                }
            }
            else
            {
                parser.SkipThisAndNestedEvents(); // valor vacío
            }

            // Solo partidas; sin etiquetas también cuenta (así lo trata Ludusavi)
            if (tags.Count > 0 && !tags.Contains("save")) continue;
            var any = oses.Count == 0 || oses.Contains(null);
            game.Files.Add(new ManifestFile
            {
                Path = path,
                Windows = any || oses.Contains("windows"),
                Linux = any || oses.Contains("linux"),
                Mac = any || oses.Contains("mac"),
            });
        }
    }

    private static List<string?> ParseWhenOses(IParser parser)
    {
        var result = new List<string?>();
        if (!parser.TryConsume<SequenceStart>(out _))
        {
            parser.SkipThisAndNestedEvents();
            return result;
        }
        while (!parser.TryConsume<SequenceEnd>(out _))
        {
            string? os = null;
            if (parser.TryConsume<MappingStart>(out _))
            {
                while (!parser.TryConsume<MappingEnd>(out _))
                {
                    var key = parser.Consume<Scalar>().Value;
                    if (key == "os" && parser.TryConsume<Scalar>(out var v)) os = v.Value;
                    else parser.SkipThisAndNestedEvents();
                }
            }
            else
            {
                parser.SkipThisAndNestedEvents();
            }
            result.Add(os);
        }
        return result;
    }

    private static long? ParseSteamId(IParser parser)
    {
        long? id = null;
        if (!parser.TryConsume<MappingStart>(out _))
        {
            parser.SkipThisAndNestedEvents();
            return null;
        }
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var key = parser.Consume<Scalar>().Value;
            if (key == "id" && parser.TryConsume<Scalar>(out var v) && long.TryParse(v.Value, out var n)) id = n;
            else if (key != "id") parser.SkipThisAndNestedEvents();
        }
        return id;
    }

    private static List<string> ParseCloud(IParser parser)
    {
        var stores = new List<string>();
        if (!parser.TryConsume<MappingStart>(out _))
        {
            parser.SkipThisAndNestedEvents();
            return stores;
        }
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var store = parser.Consume<Scalar>().Value;
            if (parser.TryConsume<Scalar>(out var v) && v.Value == "true") stores.Add(store);
            else if (v == null) parser.SkipThisAndNestedEvents();
        }
        return stores;
    }

    private static List<string> ParseStrings(IParser parser)
    {
        var list = new List<string>();
        if (!parser.TryConsume<SequenceStart>(out _))
        {
            parser.SkipThisAndNestedEvents();
            return list;
        }
        while (!parser.TryConsume<SequenceEnd>(out _))
        {
            if (parser.TryConsume<Scalar>(out var s)) list.Add(s.Value);
            else parser.SkipThisAndNestedEvents();
        }
        return list;
    }
}
