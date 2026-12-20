using System.Globalization;
using System.Text;
using CloudSave.Core.Sync;

namespace CloudSave.Core.Emulators;

/// <summary>Partidas de un juego encontradas en la carpeta de un emulador.</summary>
/// <param name="Key">Identificador del juego en el emulador (nombre del archivo, carpeta o serie).</param>
/// <param name="SavePath">Carpeta de partidas (la del emulador, compartida con otros juegos).</param>
/// <param name="FileFilter">Archivos de ese juego dentro de la carpeta (null: toda la carpeta).</param>
public sealed record EmulatorGame(
    string EmulatorId,
    string EmulatorName,
    string Key,
    string Name,
    string? Platform,
    string SavePath,
    string? FileFilter,
    int FileCount,
    long Bytes,
    DateTime? LastWriteUtc,
    bool ManualByDefault);

/// <summary>Un emulador encontrado en este PC y sus juegos.</summary>
public sealed record EmulatorScanResult(EmulatorDefinition Emulator, string Folder, IReadOnlyList<EmulatorGame> Games);

/// <summary>
/// Busca en este PC las carpetas de los emuladores de <see cref="EmulatorCatalog"/> y, dentro,
/// las partidas de cada juego. Solo lee: no sigue enlaces simbólicos, no entra más de dos
/// niveles y se detiene tras <see cref="MaxGamesPerFolder"/> juegos por carpeta.
/// </summary>
public static class EmulatorScanner
{
    public const int MaxGamesPerFolder = 2000;
    private const int MaxSfoDepth = 3;

    private static readonly EnumerationOptions TopLevel = new()
    {
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = true,
    };

    private static readonly EnumerationOptions Deep = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = true,
    };

    /// <summary>Todos los emuladores del catálogo que tienen carpeta en este PC.</summary>
    public static IReadOnlyList<EmulatorScanResult> Scan(EmulatorCatalog catalog, CancellationToken ct = default)
    {
        var results = new List<EmulatorScanResult>();
        var seen = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (var emulator in catalog.Emulators)
        {
            foreach (var folder in ExistingFolders(emulator.Paths.ForCurrentOs()))
            {
                ct.ThrowIfCancellationRequested();
                if (!seen.Add(emulator.Id + "\n" + folder)) continue;
                // Una carpeta general (la personal, Documentos…) nunca es la de un emulador
                if (SavePathGuard.Check(folder) != null) continue;
                var games = ScanFolder(emulator, folder, catalog.Titles, ct);
                results.Add(new EmulatorScanResult(emulator, folder, games));
            }
        }
        return results;
    }

    /// <summary>Carpetas configuradas que existen en este PC (con ~ y variables expandidas).</summary>
    public static IEnumerable<string> ExistingFolders(IEnumerable<string> configured)
    {
        foreach (var raw in configured)
        {
            string path;
            try
            {
                path = SaveSyncService.ExpandPath(raw);
                // Una variable sin definir se queda como %VAR%: no es una ruta de este equipo
                if (path.Contains('%') || path.StartsWith('$') || !Path.IsPathFullyQualified(path)) continue;
                path = Path.GetFullPath(path);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }
            if (Directory.Exists(path)) yield return path.TrimEnd('/', '\\');
        }
    }

    public static IReadOnlyList<EmulatorGame> ScanFolder(EmulatorDefinition emulator, string folder,
        IReadOnlyDictionary<string, string> titles, CancellationToken ct = default) =>
        emulator.Layout switch
        {
            SaveLayout.Files => ScanFiles(emulator, folder, titles, ct),
            SaveLayout.Folders => ScanFolders(emulator, folder, titles, ct),
            _ => ScanSingle(emulator, folder),
        };

    // ---------------------------------------------------------------- Un archivo por juego

    private static List<EmulatorGame> ScanFiles(EmulatorDefinition emulator, string folder,
        IReadOnlyDictionary<string, string> titles, CancellationToken ct)
    {
        var include = SaveFilter.Parse(emulator.Include.Length == 0 ? "*" : string.Join(';', emulator.Include))!;
        var games = new List<EmulatorGame>();

        var places = new List<(string Dir, string Prefix, string? Platform)> { (folder, "", emulator.Platform) };
        if (emulator.Recursive)
            foreach (var sub in Directory.EnumerateDirectories(folder, "*", TopLevel).Order(StringComparer.Ordinal))
            {
                var name = Path.GetFileName(sub);
                // Las carpetas que son tarjetas de memoria (Mcd001.ps2/) no son subcarpetas de núcleo
                if (include.Matches(name)) continue;
                places.Add((sub, name + "/", emulator.PlatformBySubfolder.GetValueOrDefault(name) ?? emulator.Platform));
            }

        foreach (var (dir, prefix, platform) in places)
        {
            // Archivos con el mismo nombre y distinta extensión (Juego.srm, Juego.rtc) son un juego
            var groups = Directory.EnumerateFiles(dir, "*", TopLevel)
                .Where(f => include.Matches(Path.GetFileName(f)))
                .GroupBy(f => Path.GetFileNameWithoutExtension(f), OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase)
                .Select(g => (Base: g.Key, Files: (IEnumerable<string>)g.ToList(), Pattern: prefix + SaveFilter.Escape(g.Key) + ".*"));

            // Tarjetas de memoria de carpeta: la carpeta entera es la partida
            var folderCards = Directory.EnumerateDirectories(dir, "*", TopLevel)
                .Where(d => include.Matches(Path.GetFileName(d)))
                .Select(d => (Base: Path.GetFileNameWithoutExtension(d), Files: Directory.EnumerateFiles(d, "*", Deep),
                    Pattern: prefix + SaveFilter.Escape(Path.GetFileName(d)) + "/**"));

            foreach (var (baseName, files, pattern) in groups.Concat(folderCards).OrderBy(g => g.Base, StringComparer.CurrentCultureIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                if (games.Count >= MaxGamesPerFolder) return games;
                var (count, bytes, newest) = Stats(files);
                if (count == 0) continue;
                var name = titles.GetValueOrDefault(baseName) ?? RomName.Clean(baseName, stripExtension: false);
                games.Add(new EmulatorGame(emulator.Id, emulator.Name, baseName, name, platform, folder, pattern,
                    count, bytes, newest, emulator.ManualByDefault));
            }
        }
        return games;
    }

    // ---------------------------------------------------------------- Una carpeta por juego

    private static List<EmulatorGame> ScanFolders(EmulatorDefinition emulator, string folder,
        IReadOnlyDictionary<string, string> titles, CancellationToken ct)
    {
        var games = new List<EmulatorGame>();
        var comparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var subpath = emulator.FolderSubpath?.Trim('/');
        var include = emulator.Include.Length == 0 ? null : SaveFilter.Parse(string.Join(';', emulator.Include));

        var groups = Directory.EnumerateDirectories(folder, "*", TopLevel)
            .Select(d => Path.GetFileName(d))
            .Where(n => include == null || include.Matches(n))
            .GroupBy(n => emulator.GroupByPrefix > 0 && n.Length >= emulator.GroupByPrefix ? n[..emulator.GroupByPrefix] : n, comparer)
            .OrderBy(g => g.Key, StringComparer.Ordinal);

        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            if (games.Count >= MaxGamesPerFolder) break;
            var grouped = emulator.GroupByPrefix > 0 && group.Key.Length == emulator.GroupByPrefix;
            var dirs = group.Select(n => subpath == null ? Path.Combine(folder, n) : Path.Combine(folder, n, subpath))
                .Where(Directory.Exists).ToList();
            if (dirs.Count == 0) continue;

            var (count, bytes, newest) = Stats(dirs.SelectMany(d => Directory.EnumerateFiles(d, "*", Deep)));
            if (count == 0) continue;

            var head = SaveFilter.Escape(group.Key) + (grouped ? "*" : "");
            var pattern = subpath == null ? head + "/**" : $"{head}/{subpath}/**";
            var name = titles.GetValueOrDefault(group.Key) ?? NameOf(emulator, folder, group.ToList(), group.Key);
            games.Add(new EmulatorGame(emulator.Id, emulator.Name, group.Key, name, emulator.Platform, folder, pattern,
                count, bytes, newest, emulator.ManualByDefault));
        }
        return games;
    }

    private static string NameOf(EmulatorDefinition emulator, string folder, IReadOnlyList<string> dirs, string key)
    {
        switch (emulator.NameFrom)
        {
            case NameSource.Sfo:
                foreach (var dir in dirs)
                    if (FindSfo(Path.Combine(folder, dir), 0) is { } sfo && ParamSfo.ReadTitle(sfo) is { Length: > 0 } title)
                        return title;
                break;
            case NameSource.HexAscii:
                if (HexAscii(key) is { } id) return id;
                break;
        }
        return RomName.Clean(key, stripExtension: false);
    }

    private static string? FindSfo(string dir, int depth)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", TopLevel))
                if (Path.GetFileName(file).Equals("PARAM.SFO", StringComparison.OrdinalIgnoreCase))
                    return file;
            if (depth >= MaxSfoDepth) return null;
            foreach (var sub in Directory.EnumerateDirectories(dir, "*", TopLevel).Order(StringComparer.Ordinal))
                if (FindSfo(sub, depth + 1) is { } found)
                    return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>«52534245» → «RSBE» (identificador de juego de Wii), o null si no son letras y números.</summary>
    public static string? HexAscii(string hex)
    {
        if (hex.Length != 8) return null;
        var sb = new StringBuilder(4);
        for (var i = 0; i < 8; i += 2)
        {
            if (!byte.TryParse(hex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b)) return null;
            var c = (char)b;
            if (!char.IsAsciiLetterOrDigit(c)) return null;
            sb.Append(c);
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- Toda la carpeta

    private static List<EmulatorGame> ScanSingle(EmulatorDefinition emulator, string folder)
    {
        var filter = emulator.Include.Length == 0 ? null : SaveFilter.Parse(string.Join(';', emulator.Include));
        var (count, bytes, newest) = Stats(SaveArchive.ListFiles(folder, filter).Select(f => f.Full));
        if (count == 0) return [];
        return [new EmulatorGame(emulator.Id, emulator.Name, emulator.Id, emulator.Title ?? emulator.Name, emulator.Platform,
            folder, filter?.Text, count, bytes, newest, emulator.ManualByDefault)];
    }

    private static (int Count, long Bytes, DateTime? Newest) Stats(IEnumerable<string> files)
    {
        int count = 0;
        long bytes = 0;
        DateTime? newest = null;
        foreach (var file in files)
        {
            try
            {
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                count++;
                bytes += info.Length;
                if (newest == null || info.LastWriteTimeUtc > newest) newest = info.LastWriteTimeUtc;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return (count, bytes, newest);
    }
}
