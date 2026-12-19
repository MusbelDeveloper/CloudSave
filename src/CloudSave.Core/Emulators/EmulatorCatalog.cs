using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CloudSave.Core.Configuration;
using CloudSave.Core.Localization;
using CloudSave.Core.Sync;

namespace CloudSave.Core.Emulators;

/// <summary>Cómo están organizadas las partidas dentro de la carpeta de un emulador.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SaveLayout>))]
public enum SaveLayout
{
    /// <summary>Un archivo (o varios con el mismo nombre) por juego: saves de RetroArch, memcards de PCSX2…</summary>
    Files,
    /// <summary>Una subcarpeta por juego: PPSSPP, RPCS3, Vita3K, shadPS4, Ryujinx…</summary>
    Folders,
    /// <summary>Toda la carpeta (o los archivos de <c>include</c>) es una sola entrada.</summary>
    Single,
}

/// <summary>De dónde sale el nombre de cada juego encontrado.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NameSource>))]
public enum NameSource
{
    /// <summary>El nombre del archivo o carpeta, limpio de etiquetas como «(USA)» o «[!]».</summary>
    File,
    /// <summary>El título que hay en PARAM.SFO (PSP, PS3, PS Vita, PS4); si no hay, el de la carpeta.</summary>
    Sfo,
    /// <summary>La carpeta es un identificador en hexadecimal de 4 letras ASCII (Wii: 52534245 → RSBE).</summary>
    HexAscii,
}

public sealed class PlatformDefinition
{
    public string Name { get; set; } = "";
    /// <summary>Plataformas de IGDB, para buscar la portada correcta.</summary>
    public int[] Igdb { get; set; } = [];
    /// <summary>Consola en RetroAchievements (0 si no tiene).</summary>
    public int RetroAchievements { get; set; }
}

public sealed class EmulatorPaths
{
    public string[] Windows { get; set; } = [];
    public string[] Linux { get; set; } = [];
    public string[] Macos { get; set; } = [];

    public string[] ForCurrentOs() =>
        OperatingSystem.IsWindows() ? Windows : OperatingSystem.IsMacOS() ? Macos : Linux;
}

/// <summary>Archivo donde el emulador apunta cuánto has jugado a cada juego.</summary>
public sealed class PlaytimeSource
{
    public EmulatorPaths Paths { get; set; } = new();
}

public sealed class EmulatorDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>true: se quita de la lista (para desactivar uno de los que vienen con CloudSave).</summary>
    public bool Disabled { get; set; }
    /// <summary>Plataforma de los juegos que encuentra (si es una sola).</summary>
    public string? Platform { get; set; }
    /// <summary>Subcarpeta → plataforma (p. ej. RetroArch con las partidas ordenadas por núcleo).</summary>
    public Dictionary<string, string> PlatformBySubfolder { get; set; } = new();
    /// <summary>Carpetas de partidas en cada sistema. Admiten ~ y variables como %APPDATA%.</summary>
    public EmulatorPaths Paths { get; set; } = new();
    public SaveLayout Layout { get; set; } = SaveLayout.Files;
    /// <summary>Patrones de los archivos o carpetas que son partidas (vacío: todos).</summary>
    public string[] Include { get; set; } = [];
    /// <summary>Busca también en las subcarpetas (un nivel), con el layout Files.</summary>
    public bool Recursive { get; set; }
    /// <summary>Con el layout Folders: agrupa las carpetas cuyos N primeros caracteres coinciden (PPSSPP: ULUS10041DATA00, ULUS10041DATA01…).</summary>
    public int GroupByPrefix { get; set; }
    /// <summary>Con el layout Folders: solo esta subcarpeta de cada juego es la partida (Citra: data, Cemu: user).</summary>
    public string? FolderSubpath { get; set; }
    public NameSource NameFrom { get; set; } = NameSource.File;
    /// <summary>Nombre de la entrada con el layout Single.</summary>
    public string? Title { get; set; }
    /// <summary>Sincronizar a mano por defecto (p. ej. memcards que el emulador reescribe mientras juegas).</summary>
    public bool ManualByDefault { get; set; }
    public PlaytimeSource? Playtime { get; set; }
}

/// <summary>Contenido de emulators.json (el que viene con CloudSave o el del usuario).</summary>
public sealed class EmulatorConfigFile
{
    public int Version { get; set; } = 1;
    /// <summary>false: no se usan los emuladores que vienen con CloudSave, solo los de este archivo.</summary>
    public bool UseDefaults { get; set; } = true;
    public Dictionary<string, PlatformDefinition> Platforms { get; set; } = new();
    public List<EmulatorDefinition> Emulators { get; set; } = new();
    /// <summary>Identificador de juego (carpeta o serie) → nombre, para los que no lo dicen ellos mismos.</summary>
    public Dictionary<string, string> Titles { get; set; } = new();
}

/// <summary>
/// Emuladores que CloudSave sabe buscar: los que vienen con el programa (Emulators/emulators.json,
/// incluido en el ensamblado) más los del archivo del usuario, que puede añadir emuladores,
/// cambiar uno existente (mismo id) o quitarlo ("disabled": true). El archivo del usuario
/// se valida entero: con un error, se avisa y se usan solo los de CloudSave.
///
/// La configuración solo dice dónde mirar: CloudSave la lee, nunca ejecuta nada de ella,
/// y las carpetas que proponga se comprueban igual que las que se escriben a mano.
/// </summary>
public sealed class EmulatorCatalog
{
    public const long MaxFileBytes = 1024 * 1024;
    public const int MaxEmulators = 200;
    public const int MaxPathsPerOs = 16;
    public const int MaxTitles = 20_000;
    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9_-]{0,39}$", RegexOptions.CultureInvariant);

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // Un nombre mal escrito («inclde») es un error, no algo que se ignora en silencio
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 16,
    };

    private EmulatorCatalog(IReadOnlyList<EmulatorDefinition> emulators,
        IReadOnlyDictionary<string, PlatformDefinition> platforms, IReadOnlyDictionary<string, string> titles,
        string userFile, string? userError)
    {
        Emulators = emulators;
        Platforms = platforms;
        Titles = titles;
        UserFile = userFile;
        UserError = userError;
    }

    public IReadOnlyList<EmulatorDefinition> Emulators { get; }
    public IReadOnlyDictionary<string, PlatformDefinition> Platforms { get; }
    public IReadOnlyDictionary<string, string> Titles { get; }
    /// <summary>Archivo de configuración del usuario (exista o no).</summary>
    public string UserFile { get; }
    /// <summary>Por qué no se ha podido usar el archivo del usuario, o null si está bien (o no existe).</summary>
    public string? UserError { get; }
    public bool UserFileExists => File.Exists(UserFile);

    public PlatformDefinition? Platform(string? id) =>
        id != null && Platforms.TryGetValue(id, out var p) ? p : null;

    /// <summary>Plataformas de IGDB de una plataforma (vacío si no se conoce).</summary>
    public IReadOnlyList<int> IgdbPlatforms(string? platformId) => Platform(platformId)?.Igdb ?? [];

    /// <summary>Dónde está el archivo del usuario: el de las opciones, o emulators.json en la carpeta de configuración.</summary>
    public static string DefaultUserFile(EmulatorOptions? options = null) =>
        string.IsNullOrWhiteSpace(options?.ConfigFile)
            ? Path.Combine(AppPaths.ConfigDir, "emulators.json")
            : Path.GetFullPath(SaveSyncService.ExpandPath(options.ConfigFile));

    /// <summary>Carga los emuladores de CloudSave y los del usuario.</summary>
    public static EmulatorCatalog Load(EmulatorOptions? options = null) => Load(DefaultUserFile(options));

    public static EmulatorCatalog Load(string userFile)
    {
        var defaults = Defaults();
        EmulatorConfigFile? user = null;
        string? error = null;
        try
        {
            user = ReadUserFile(userFile);
        }
        catch (InvalidDataException e)
        {
            error = e.Message;
        }
        return Merge(defaults, user, userFile, error);
    }

    /// <summary>La configuración que viene con CloudSave.</summary>
    public static EmulatorConfigFile Defaults()
    {
        using var stream = typeof(EmulatorCatalog).Assembly.GetManifestResourceStream("CloudSave.Core.Emulators.emulators.json")
                           ?? throw new InvalidOperationException("Falta emulators.json en el ensamblado");
        var config = JsonSerializer.Deserialize<EmulatorConfigFile>(stream, Json)
                     ?? throw new InvalidOperationException("emulators.json vacío");
        Validate(config, "emulators.json");
        return config;
    }

    /// <summary>El texto de la configuración que viene con CloudSave (para copiarla y editarla).</summary>
    public static string DefaultsText()
    {
        using var stream = typeof(EmulatorCatalog).Assembly.GetManifestResourceStream("CloudSave.Core.Emulators.emulators.json")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Lee y valida el archivo del usuario; null si no existe.</summary>
    public static EmulatorConfigFile? ReadUserFile(string file)
    {
        if (!File.Exists(file)) return null;
        string text;
        try
        {
            if (new FileInfo(file).Length > MaxFileBytes)
                throw new InvalidDataException(L.T($"{file} es demasiado grande (máximo 1 MB)."));
            text = File.ReadAllText(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException(L.T($"No se puede leer {file}: {e.Message}"));
        }
        return Parse(text, file);
    }

    /// <summary>Interpreta y valida una configuración; lanza InvalidDataException con un mensaje para el usuario.</summary>
    public static EmulatorConfigFile Parse(string text, string source)
    {
        EmulatorConfigFile? config;
        try
        {
            config = JsonSerializer.Deserialize<EmulatorConfigFile>(text, Json);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException(L.T($"{source} no es un JSON válido: {e.Message}"));
        }
        if (config == null) throw new InvalidDataException(L.T($"{source} está vacío."));
        Validate(config, source);
        return config;
    }

    /// <summary>Junta la configuración de CloudSave con la del usuario (la del usuario manda).</summary>
    public static EmulatorCatalog Merge(EmulatorConfigFile defaults, EmulatorConfigFile? user, string userFile, string? userError = null)
    {
        var platforms = new Dictionary<string, PlatformDefinition>(StringComparer.OrdinalIgnoreCase);
        var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var emulators = new List<EmulatorDefinition>();

        var useDefaults = user?.UseDefaults ?? true;
        if (useDefaults)
        {
            foreach (var (k, v) in defaults.Platforms) platforms[k] = v;
            foreach (var (k, v) in defaults.Titles) titles[k] = v;
            emulators.AddRange(defaults.Emulators);
        }
        if (user != null)
        {
            foreach (var (k, v) in user.Platforms) platforms[k] = v;
            foreach (var (k, v) in user.Titles) titles[k] = v;
            foreach (var e in user.Emulators)
            {
                emulators.RemoveAll(x => string.Equals(x.Id, e.Id, StringComparison.OrdinalIgnoreCase));
                if (!e.Disabled) emulators.Add(e);
            }
        }

        // Una plataforma desconocida después de juntar las dos no es un error grave: el
        // emulador funciona, solo que sin portadas filtradas por plataforma
        return new EmulatorCatalog(emulators.Where(e => !e.Disabled).ToList(), platforms, titles, userFile, userError);
    }

    /// <summary>Comprueba todo lo que el usuario puede escribir en el archivo.</summary>
    public static void Validate(EmulatorConfigFile config, string source)
    {
        void Fail(string message) => throw new InvalidDataException($"{source}: {message}");

        if (config.Version != 1) Fail(L.T($"versión {config.Version} no admitida (tiene que ser 1)."));
        if (config.Emulators.Count > MaxEmulators) Fail(L.T($"demasiados emuladores (máximo {MaxEmulators})."));
        if (config.Titles.Count > MaxTitles) Fail(L.T($"demasiados títulos (máximo {MaxTitles})."));

        foreach (var (id, p) in config.Platforms)
        {
            if (!IdPattern.IsMatch(id)) Fail(L.T($"«{id}» no vale como identificador de plataforma (minúsculas, números, «-» y «_»)."));
            if (p == null || p.Name.Length is 0 or > 80) Fail(L.T($"la plataforma «{id}» necesita un nombre (máximo 80 caracteres)."));
            if (p!.Igdb.Length > 16 || p.Igdb.Any(i => i is <= 0 or > 100_000)) Fail(L.T($"plataformas de IGDB no válidas en «{id}»."));
            if (p.RetroAchievements is < 0 or > 1000) Fail(L.T($"consola de RetroAchievements no válida en «{id}»."));
        }

        foreach (var (key, title) in config.Titles)
            if (key.Length is 0 or > 64 || string.IsNullOrWhiteSpace(title) || title.Length > 200 || title.Any(char.IsControl))
                Fail(L.T($"título no válido para «{key}»."));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in config.Emulators)
        {
            if (e == null) Fail(L.T("hay un emulador vacío."));
            if (!IdPattern.IsMatch(e!.Id)) Fail(L.T($"«{e.Id}» no vale como identificador de emulador (minúsculas, números, «-» y «_»)."));
            if (!seen.Add(e.Id)) Fail(L.T($"el emulador «{e.Id}» está repetido."));
            if (e.Disabled) continue; // para quitar uno de CloudSave basta con el id
            if (e.Name.Length is 0 or > 80 || e.Name.Any(char.IsControl)) Fail(L.T($"el emulador «{e.Id}» necesita un nombre (máximo 80 caracteres)."));
            if (e.Platform != null && !IdPattern.IsMatch(e.Platform)) Fail(L.T($"plataforma no válida en «{e.Id}»."));
            foreach (var (sub, platform) in e.PlatformBySubfolder)
                if (sub.Length is 0 or > 80 || sub.Contains('/') || sub.Contains('\\') || sub is "." or ".." || !IdPattern.IsMatch(platform))
                    Fail(L.T($"platformBySubfolder no válido en «{e.Id}»."));
            ValidatePaths(e.Paths, e.Id, Fail);
            if (e.Playtime != null) ValidatePaths(e.Playtime.Paths, e.Id, Fail);
            if (e.Include.Length > SaveFilter.MaxPatterns) Fail(L.T($"demasiados patrones en «{e.Id}»."));
            foreach (var pattern in e.Include)
            {
                // Un patrón de include es un nombre dentro de la carpeta: sin '/' ni '..'
                if (pattern.Contains('/') || pattern.Contains('\\') || SaveFilter.Validate(pattern) is not null)
                    Fail(L.T($"patrón «{pattern}» no válido en «{e.Id}» (solo nombres de archivo, con * y ?)."));
            }
            if (e.FolderSubpath is { } sp && (SaveFilter.Validate(sp) is not null || sp.Contains('*') || sp.Contains('?')))
                Fail(L.T($"folderSubpath no válido en «{e.Id}»."));
            if (e.GroupByPrefix is < 0 or > 64) Fail(L.T($"groupByPrefix no válido en «{e.Id}» (de 0 a 64)."));
            if (e.Title is { } t && (t.Length is 0 or > 120 || t.Any(char.IsControl))) Fail(L.T($"título no válido en «{e.Id}»."));
            if (!Enum.IsDefined(e.Layout) || !Enum.IsDefined(e.NameFrom)) Fail(L.T($"layout o nameFrom no válido en «{e.Id}»."));
        }
    }

    private static void ValidatePaths(EmulatorPaths? paths, string id, Action<string> fail)
    {
        if (paths == null) { fail(L.T($"faltan las carpetas de «{id}».")); return; }
        foreach (var list in new[] { paths.Windows, paths.Linux, paths.Macos })
        {
            if (list == null) { fail(L.T($"faltan las carpetas de «{id}».")); return; }
            if (list.Length > MaxPathsPerOs) fail(L.T($"demasiadas carpetas en «{id}» (máximo {MaxPathsPerOs} por sistema)."));
            foreach (var path in list)
            {
                if (string.IsNullOrWhiteSpace(path) || path.Length > 400 || path.Any(char.IsControl))
                    fail(L.T($"carpeta no válida en «{id}»."));
                // Rutas completas (o con ~ / %VARIABLE%), nunca relativas ni con «..»
                var segments = path.Replace('\\', '/').Split('/');
                if (segments.Any(s => s == ".."))
                    fail(L.T($"«{path}» en «{id}» no puede contener «..»."));
                var looksAbsolute = path.StartsWith('~') || path.StartsWith('/') || path.StartsWith('%') ||
                                    path.StartsWith('$') || (path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':');
                if (!looksAbsolute)
                    fail(L.T($"«{path}» en «{id}» tiene que ser una ruta completa (empieza por ~, /, %VARIABLE% o C:\\)."));
            }
        }
    }

    /// <summary>
    /// Crea el archivo del usuario con una plantilla para empezar (si no existe). Devuelve su ruta.
    /// </summary>
    public static string CreateUserTemplate(string file)
    {
        if (File.Exists(file)) return file;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        const string template = """
            {
              // Tus emuladores para CloudSave. Se suman a los que ya trae CloudSave:
              //  - un emulador con el mismo "id" que uno de CloudSave lo sustituye;
              //  - { "id": "retroarch", "disabled": true } lo quita;
              //  - "useDefaults": false usa solo los de este archivo.
              // Puedes guardar este archivo en tu propio repositorio y apuntar a él con la
              // variable de entorno CLOUDSAVE_Emulators__ConfigFile.
              // Ejemplo completo: Ajustes → Emuladores → «Ver la configuración de CloudSave».
              "version": 1,
              "useDefaults": true,
              "platforms": {},
              "emulators": [
                // {
                //   "id": "mi-emulador",
                //   "name": "Mi emulador",
                //   "platform": "snes",
                //   "paths": { "windows": ["%APPDATA%/MiEmu/saves"], "linux": ["~/.config/miemu/saves"], "macos": [] },
                //   "layout": "files",
                //   "include": ["*.srm"]
                // }
              ],
              "titles": {
                // "SLUS-21386": "Tales of the Abyss"
              }
            }
            """;
        File.WriteAllText(file, template);
        return file;
    }
}
