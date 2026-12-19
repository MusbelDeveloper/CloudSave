using System.Text.RegularExpressions;

namespace CloudSave.Core.SaveLocations;

/// <summary>Carpeta de partidas propuesta para un juego.</summary>
/// <param name="Path">Ruta completa.</param>
/// <param name="Exists">Si ya existe en este PC (el juego ya ha guardado aquí).</param>
/// <param name="ViaProton">Si está dentro del prefijo de Proton de Steam (juego de Windows en Linux).</param>
public sealed record SaveLocationGuess(string Path, bool Exists, bool ViaProton);

/// <summary>Las carpetas de este PC que sustituyen a los marcadores del manifiesto.</summary>
public sealed class SaveLocationEnvironment
{
    public bool IsWindows { get; init; }
    public bool IsMac { get; init; }
    public string Home { get; init; } = "";
    public string UserName { get; init; } = "";
    /// <summary>Marcadores con su carpeta (&lt;home&gt;, &lt;winAppData&gt;, &lt;xdgConfig&gt;…).</summary>
    public Dictionary<string, string> Folders { get; init; } = new();
    /// <summary>Bibliotecas de Steam (carpetas que contienen steamapps), para los prefijos de Proton.</summary>
    public List<string> SteamLibraries { get; init; } = new();

    public static SaveLocationEnvironment Current()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
            var folders = new Dictionary<string, string>
            {
                ["<home>"] = home,
                ["<winAppData>"] = F(Environment.SpecialFolder.ApplicationData),
                ["<winLocalAppData>"] = F(Environment.SpecialFolder.LocalApplicationData),
                ["<winLocalAppDataLow>"] = System.IO.Path.Combine(home, "AppData", "LocalLow"),
                ["<winDocuments>"] = F(Environment.SpecialFolder.MyDocuments),
                ["<winProgramData>"] = F(Environment.SpecialFolder.CommonApplicationData),
            };
            var pub = Environment.GetEnvironmentVariable("PUBLIC");
            if (!string.IsNullOrEmpty(pub)) folders["<winPublic>"] = pub;
            return new SaveLocationEnvironment { IsWindows = true, Home = home, UserName = Environment.UserName, Folders = folders };
        }

        // En macOS, Ludusavi usa ~/Library/Preferences como <xdgConfig> y ~/Library/Application Support como <xdgData>
        if (OperatingSystem.IsMacOS())
        {
            return new SaveLocationEnvironment
            {
                IsMac = true,
                Home = home,
                UserName = Environment.UserName,
                Folders = new()
                {
                    ["<home>"] = home,
                    ["<xdgConfig>"] = System.IO.Path.Combine(home, "Library", "Preferences"),
                    ["<xdgData>"] = System.IO.Path.Combine(home, "Library", "Application Support"),
                },
            };
        }

        string Xdg(string variable, string fallback)
        {
            var v = Environment.GetEnvironmentVariable(variable);
            return !string.IsNullOrEmpty(v) && System.IO.Path.IsPathRooted(v) ? v : System.IO.Path.Combine(home, fallback);
        }
        var xdgData = Xdg("XDG_DATA_HOME", ".local/share");
        return new SaveLocationEnvironment
        {
            IsWindows = false,
            Home = home,
            UserName = Environment.UserName,
            Folders = new()
            {
                ["<home>"] = home,
                ["<xdgConfig>"] = Xdg("XDG_CONFIG_HOME", ".config"),
                ["<xdgData>"] = xdgData,
            },
            SteamLibraries = FindSteamLibraries(home, xdgData),
        };
    }

    /// <summary>Steam (normal o Flatpak) y las otras bibliotecas que tenga en libraryfolders.vdf.</summary>
    private static List<string> FindSteamLibraries(string home, string xdgData)
    {
        var roots = new[]
        {
            System.IO.Path.Combine(xdgData, "Steam"),
            System.IO.Path.Combine(home, ".steam", "steam"),
            System.IO.Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
        };
        var result = new List<string>();
        void Add(string dir)
        {
            if (!Directory.Exists(System.IO.Path.Combine(dir, "steamapps"))) return;
            var full = System.IO.Path.GetFullPath(dir);
            try { full = new DirectoryInfo(full).ResolveLinkTarget(true)?.FullName ?? full; } catch (IOException) { }
            if (!result.Contains(full)) result.Add(full);
        }
        foreach (var root in roots)
        {
            Add(root);
            var vdf = System.IO.Path.Combine(root, "steamapps", "libraryfolders.vdf");
            try
            {
                if (!File.Exists(vdf) || new FileInfo(vdf).Length > 1_000_000) continue;
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    Add(m.Groups[1].Value.Replace("\\\\", "\\"));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return result;
    }
}

/// <summary>
/// Convierte las rutas del manifiesto de Ludusavi en carpetas de este PC. CloudSave sincroniza
/// carpetas enteras: de «…/Hollow Knight/*.dat» se propone «…/Hollow Knight».
/// </summary>
public static class SaveLocationFinder
{
    public static IReadOnlyList<SaveLocationGuess> Find(ManifestGame game, SaveLocationEnvironment env)
    {
        var candidates = new List<SaveLocationGuess>();
        foreach (var file in game.Files)
        {
            if (env.IsWindows ? file.Windows : env.IsMac ? file.Mac : file.Linux)
                Add(candidates, Resolve(file.Path, env.Folders, env.UserName), viaProton: false);

            // Juego de Windows en Linux con Proton: las carpetas de Windows están en su prefijo
            if (!env.IsWindows && !env.IsMac && file.Windows && game.SteamId is { } steamId)
                foreach (var library in env.SteamLibraries)
                {
                    var driveC = Path.Combine(library, "steamapps", "compatdata", steamId.ToString(), "pfx", "drive_c");
                    if (!Directory.Exists(driveC)) continue; // el juego no se ha ejecutado con Proton aquí
                    foreach (var folders in ProtonFolders(driveC))
                        Add(candidates, Resolve(file.Path, folders, "steamuser"), viaProton: true);
                }
        }

        // Primero las que tienen archivos (la usada más recientemente antes), luego las que existen
        // vacías, luego el resto, en el orden del manifiesto
        return candidates
            .Select((c, i) => (c, i, used: c.Exists ? LastUsedUtc(c.Path) : null))
            .OrderBy(x => x.used != null ? 0 : x.c.Exists ? 1 : 2)
            .ThenByDescending(x => x.used)
            .ThenBy(x => x.i)
            .Select(x => x.c).ToList();
    }

    private static void Add(List<SaveLocationGuess> list, string? path, bool viaProton)
    {
        if (path == null) return;
        var exists = Directory.Exists(path);
        if (!exists && File.Exists(path)) // una ruta de archivo sin comodines: su carpeta
        {
            path = Path.GetDirectoryName(path)!;
            exists = true;
        }
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (list.Any(c => string.Equals(c.Path, path, comparison))) return;
        list.Add(new SaveLocationGuess(path, exists, viaProton));
    }

    /// <summary>
    /// Sustituye los marcadores y corta la ruta en el primer comodín o marcador que no se
    /// puede resolver (&lt;storeUserId&gt;, *.sav…). Null si no empieza por una carpeta conocida
    /// o si no queda al menos una carpeta del juego por debajo de ella.
    /// </summary>
    public static string? Resolve(string manifestPath, IReadOnlyDictionary<string, string> folders, string userName)
    {
        var parts = manifestPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !folders.TryGetValue(parts[0], out var basePath) || string.IsNullOrEmpty(basePath))
            return null;

        var literal = new List<string>();
        foreach (var raw in parts.Skip(1))
        {
            var part = raw.Replace("<osUserName>", userName);
            if (part is "." or ".." || part.IndexOfAny(['<', '>', '*', '?', '[', ']']) >= 0) break;
            literal.Add(part);
        }
        if (literal.Count == 0) return null; // sería la carpeta general (AppData, Documentos…)

        // Un archivo concreto («…/Juego/save.dat») que aún no existe: se propone su carpeta
        if (literal.Count >= 2 && Regex.IsMatch(literal[^1], @"\.[A-Za-z0-9]{1,5}$")
            && !Directory.Exists(Path.Combine([basePath, .. literal])))
            literal.RemoveAt(literal.Count - 1);

        return Path.Combine([basePath, .. literal]);
    }

    private static IEnumerable<Dictionary<string, string>> ProtonFolders(string driveC)
    {
        var home = Path.Combine(driveC, "users", "steamuser");
        foreach (var documents in new[] { "Documents", "My Documents" })
            yield return new Dictionary<string, string>
            {
                ["<home>"] = home,
                ["<winAppData>"] = Path.Combine(home, "AppData", "Roaming"),
                ["<winLocalAppData>"] = Path.Combine(home, "AppData", "Local"),
                ["<winLocalAppDataLow>"] = Path.Combine(home, "AppData", "LocalLow"),
                ["<winDocuments>"] = Path.Combine(home, documents),
                ["<winProgramData>"] = Path.Combine(driveC, "ProgramData"),
                ["<winPublic>"] = Path.Combine(driveC, "users", "Public"),
            };
    }

    /// <summary>Fecha del archivo más reciente de la carpeta (primer nivel), o null si está vacía.</summary>
    private static DateTime? LastUsedUtc(string dir)
    {
        try
        {
            DateTime? newest = null;
            foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos().Take(500))
                if (newest == null || entry.LastWriteTimeUtc > newest) newest = entry.LastWriteTimeUtc;
            return newest;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}
