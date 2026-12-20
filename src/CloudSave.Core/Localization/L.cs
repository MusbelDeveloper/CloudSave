using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace CloudSave.Core.Localization;

/// <summary>
/// Traducción de los textos del programa. El texto en español del código es la clave: en
/// inglés se busca en el catálogo en.json (español → inglés), en japonés en ja.json
/// (español → japonés) y, si falta, se deja en español.
/// <code>
/// L.T("Biblioteca")
/// L.T($"Sincronizando {juego}…")   // clave: "Sincronizando {0}…"
/// </code>
/// Hasta que se llama a <see cref="Use"/> todo queda en español (así las pruebas no dependen
/// del idioma del sistema).
/// </summary>
public static class L
{
    public const string Spanish = "es";
    public const string English = "en";
    public const string Japanese = "ja";

    private static IReadOnlyDictionary<string, string>? _catalog;

    /// <summary>Idioma en uso: "es", "en" o "ja".</summary>
    public static string Language { get; private set; } = Spanish;

    public static bool IsEnglish => Language == English;

    /// <summary>
    /// Elige el idioma: "es", "en", "ja" o vacío para el del sistema (español o japonés si el
    /// sistema está en uno de ellos; si no, inglés).
    /// </summary>
    public static void Use(string? preference, CultureInfo? system = null)
    {
        var language = preference is Spanish or English or Japanese
            ? preference
            : (system ?? CultureInfo.CurrentUICulture).TwoLetterISOLanguageName switch
            {
                Spanish => Spanish,
                Japanese => Japanese,
                _ => English,
            };
        _catalog = language == Spanish ? null : CatalogFor(language);
        Language = language;
    }

    /// <summary>El texto en el idioma elegido.</summary>
    public static string T(string spanish) =>
        _catalog != null && _catalog.TryGetValue(spanish, out var english) ? english : spanish;

    /// <summary>Texto con valores: la clave es el texto con {0}, {1}… en lugar de los valores.</summary>
    public static string T(ref Text text) =>
        string.Format(CultureInfo.CurrentCulture, T(text.Format), text.Arguments);

    /// <summary>Todas las traducciones al inglés (para las pruebas).</summary>
    public static IReadOnlyDictionary<string, string> Catalog => CatalogFor(English);

    private static readonly Dictionary<string, IReadOnlyDictionary<string, string>> Loaded = new();

    /// <summary>Catálogo de un idioma ("en" o "ja").</summary>
    public static IReadOnlyDictionary<string, string> CatalogFor(string language)
    {
        lock (Loaded)
        {
            if (Loaded.TryGetValue(language, out var cached)) return cached;
            using var stream = typeof(L).Assembly.GetManifestResourceStream($"CloudSave.Core.Localization.{language}.json")
                               ?? throw new InvalidOperationException($"Falta el catálogo {language}.json");
            var catalog = JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new();
            Loaded[language] = catalog;
            return catalog;
        }
    }

    /// <summary>Convierte $"…{x}…" en el formato "…{0}…" y sus valores.</summary>
    [InterpolatedStringHandler]
    public ref struct Text
    {
        private readonly StringBuilder _format;
        private readonly List<object?> _arguments;

        public Text(int literalLength, int formattedCount)
        {
            _format = new StringBuilder(literalLength + formattedCount * 4);
            _arguments = new List<object?>(formattedCount);
        }

        public void AppendLiteral(string value) => _format.Append(value.Replace("{", "{{").Replace("}", "}}"));

        public void AppendFormatted<T>(T value) => AppendFormatted(value, null);

        public void AppendFormatted<T>(T value, string? format)
        {
            _format.Append('{').Append(_arguments.Count);
            if (!string.IsNullOrEmpty(format)) _format.Append(':').Append(format);
            _format.Append('}');
            _arguments.Add(value);
        }

        internal readonly string Format => _format.ToString();
        internal readonly object?[] Arguments => _arguments.ToArray();
    }
}
