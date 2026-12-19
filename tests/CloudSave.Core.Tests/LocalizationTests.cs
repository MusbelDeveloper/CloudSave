using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using CloudSave.Core.Localization;

namespace CloudSave.Core.Tests;

// El idioma es global: estas pruebas no se ejecutan a la vez que las demás
[CollectionDefinition(nameof(LocalizationTests), DisableParallelization = true)]
public sealed class LocalizationCollection;

[Collection(nameof(LocalizationTests))]
public sealed class LocalizationTests : IDisposable
{
    public void Dispose() => L.Use(L.Spanish);

    [Fact]
    public void Spanish_is_the_default_and_English_translates_with_values()
    {
        L.Use(L.Spanish);
        var juegos = 3;
        Assert.Equal("Biblioteca", L.T("Biblioteca"));
        Assert.Equal("3 juegos", L.T($"{juegos} juegos"));

        L.Use(L.English);
        Assert.Equal("Library", L.T("Biblioteca"));
        Assert.Equal("3 games", L.T($"{juegos} juegos"));
        Assert.Equal("Sync all", L.T("Sincronizar todo"));
        var name = "Celeste";
        Assert.Equal("Edit “Celeste”", L.T($"Editar «{name}»"));
        // Sin traducción: se queda el texto original
        Assert.Equal("texto sin traducir", L.T("texto sin traducir"));
    }

    [Fact]
    public void The_system_language_decides_when_there_is_no_preference()
    {
        L.Use("", new CultureInfo("es-MX"));
        Assert.Equal(L.Spanish, L.Language);
        L.Use("", new CultureInfo("en-GB"));
        Assert.Equal(L.English, L.Language);
        L.Use("", new CultureInfo("fr-FR")); // ni español ni inglés: inglés
        Assert.Equal(L.English, L.Language);
        L.Use("es", new CultureInfo("en-US")); // la preferencia manda
        Assert.Equal(L.Spanish, L.Language);
        L.Use("", new CultureInfo("ja-JP"));
        Assert.Equal(L.Japanese, L.Language);
        L.Use("ja", new CultureInfo("es-ES"));
        Assert.Equal(L.Japanese, L.Language);
        L.Use("xx", new CultureInfo("ja-JP")); // preferencia desconocida: la del sistema
        Assert.Equal(L.Japanese, L.Language);
    }

    [Fact]
    public void Japanese_translates_with_values()
    {
        L.Use(L.Japanese);
        var juegos = 3;
        Assert.Equal("ライブラリ", L.T("Biblioteca"));
        Assert.Equal("3 本のゲーム", L.T($"{juegos} juegos"));
        Assert.Equal("texto sin traducir", L.T("texto sin traducir"));
    }

    [Fact]
    public void Interpolation_holes_become_numbered_placeholders_with_their_format()
    {
        L.Use(L.English);
        var when = new DateTime(2026, 12, 19, 10, 30, 0);
        var count = 2;
        // Clave «{0} subido(s), {1} descargado(s)» y formato propio de cada valor
        Assert.Equal("2 uploaded, 0 downloaded", L.T($"{count} subido(s), {0} descargado(s)"));
        // El formato de cada hueco se conserva (aquí sin traducción: se formatea el original)
        Assert.Equal("2026-12-19 · 2", L.T($"{when:yyyy-MM-dd} · {count}"));
    }

    [Theory]
    [InlineData(L.English)]
    [InlineData(L.Japanese)]
    public void Every_text_in_the_code_has_a_translation_with_the_same_placeholders(string language)
    {
        var keys = SourceKeys();
        Assert.True(keys.Count > 250, $"Solo se han encontrado {keys.Count} textos: ¿ha cambiado la forma de marcarlos?");

        var catalog = L.CatalogFor(language);
        var missing = keys.Where(k => !catalog.ContainsKey(k.Key)).Select(k => $"{k.Value}: {k.Key}").ToList();
        Assert.True(missing.Count == 0, $"Textos sin traducir en Localization/{language}.json:\n" + string.Join("\n", missing));

        var empty = catalog.Where(p => string.IsNullOrWhiteSpace(p.Value)).Select(p => p.Key).ToList();
        Assert.True(empty.Count == 0, "Traducciones vacías:\n" + string.Join("\n", empty));

        var unused = catalog.Keys.Where(k => !keys.ContainsKey(k)).ToList();
        Assert.True(unused.Count == 0, "Traducciones que ya no se usan:\n" + string.Join("\n", unused));

        static string Holes(string s) => string.Join(",", Regex.Matches(s, @"(?<!\{)\{\d+(:[^}]*)?\}").Select(m => m.Value).Order());
        var wrong = catalog.Where(p => Holes(p.Key) != Holes(p.Value)).Select(p => p.Key).ToList();
        Assert.True(wrong.Count == 0, "La traducción no tiene los mismos {0}, {1}…:\n" + string.Join("\n", wrong));
    }

    // ------------------------------------------------------------------ Extraer los textos del código

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CloudSave.Net8.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("No se encuentra la raíz del repositorio");
    }

    /// <summary>Clave → archivo donde aparece, de cada L.T("…") / L.T($"…") y {l:T '…'}.</summary>
    private static Dictionary<string, string> SourceKeys()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var keys = new Dictionary<string, string>();
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
                file.EndsWith(Path.Combine("Localization", "L.cs"))) continue;
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"\bL\.T\(\s*(?=\$?"")"))
                keys.TryAdd(ParseLiteral(text, m.Index + m.Length), Path.GetFileName(file));
        }
        foreach (var file in Directory.EnumerateFiles(src, "*.axaml", SearchOption.AllDirectories))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"\{l:T '([^']*)'\}"))
                keys.TryAdd(WebUtility.HtmlDecode(m.Groups[1].Value), Path.GetFileName(file));
        return keys;
    }

    /// <summary>La clave de un literal de C# ("…" o $"…"), con los huecos como {0}, {1}…</summary>
    private static string ParseLiteral(string s, int i)
    {
        var interpolated = s[i] == '$';
        if (interpolated) i++;
        i++; // comilla de apertura
        var key = new StringBuilder();
        var n = 0;
        while (true)
        {
            var c = s[i];
            if (c == '\\')
            {
                key.Append(s[i + 1] switch { 'n' => "\n", 't' => "\t", '"' => "\"", '\\' => "\\", '\'' => "'", var o => o.ToString() });
                i += 2;
            }
            else if (c == '"')
            {
                return key.ToString();
            }
            else if (interpolated && c == '{' && s[i + 1] == '{') { key.Append("{{"); i += 2; }
            else if (interpolated && c == '}' && s[i + 1] == '}') { key.Append("}}"); i += 2; }
            else if (interpolated && c == '{')
            {
                i++;
                int depth = 0, format = -1;
                char quote = '\0';
                for (; ; i++)
                {
                    var d = s[i];
                    if (quote != '\0') { if (d == '\\') i++; else if (d == quote) quote = '\0'; }
                    else if (d is '"' or '\'') quote = d;
                    else if (d is '(' or '[') depth++;
                    else if (d is ')' or ']') depth--;
                    else if (d == ':' && depth == 0 && format < 0) format = i;
                    else if (d == '}' && depth == 0) break;
                }
                key.Append('{').Append(n++);
                if (format >= 0) key.Append(':').Append(s, format + 1, i - format - 1);
                key.Append('}');
                i++;
            }
            else
            {
                key.Append(c);
                i++;
            }
        }
    }
}
