using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using CloudSave.Core.Localization;

namespace CloudSave.Core.Sync;

/// <summary>
/// Operaciones sobre una carpeta de partidas: huella del contenido, comprimir y
/// restaurar. Las rutas dentro del zip usan siempre '/', así un zip creado en
/// Windows se restaura bien en Linux y al revés.
/// </summary>
public static class SaveArchive
{
    /// <summary>Huella de una carpeta sin archivos (o que no existe).</summary>
    public static readonly string EmptyHash = Hash(Array.Empty<(string Relative, string Full)>());

    /// <summary>Límites al restaurar un zip (evitan llenar el disco con un zip malicioso o dañado).</summary>
    public const long MaxRestoreBytes = 16L * 1024 * 1024 * 1024;
    public const int MaxRestoreEntries = 200_000;

    // Los enlaces simbólicos (y las uniones de Windows) no se siguen ni se suben: en un
    // prefijo de Wine/Proton, dosdevices/z: apunta a "/" y se subiría el disco entero.
    private static readonly EnumerationOptions WalkOptions = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };

    /// <summary>
    /// Archivos de la carpeta, ordenados, con su ruta relativa normalizada a '/'.
    /// Sin enlaces simbólicos: ni a archivos ni a carpetas. Con <paramref name="filter"/>, solo
    /// los archivos del juego (en una carpeta de emulador compartida con otros juegos).
    /// </summary>
    public static List<(string Relative, string Full)> ListFiles(string directory, SaveFilter? filter = null)
    {
        if (!Directory.Exists(directory)) return new();
        return Directory.EnumerateFiles(directory, "*", WalkOptions)
            .Select(full => (Relative: Path.GetRelativePath(directory, full).Replace('\\', '/'), Full: full))
            .Where(f => filter == null || filter.Matches(f.Relative))
            .OrderBy(f => f.Relative, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// SHA-256 de rutas relativas + contenido. No depende de fechas de modificación,
    /// así que copiar los archivos o cambiar de sistema no cuenta como "cambio".
    /// </summary>
    public static string ComputeHash(string directory, SaveFilter? filter = null) => Hash(ListFiles(directory, filter));

    /// <summary>
    /// Huella del contenido de un zip. Da el mismo resultado que <see cref="ComputeHash"/>
    /// sobre la carpeta de la que salió (o en la que se restaure).
    /// </summary>
    public static string ComputeZipHash(string zipFile)
    {
        using var zip = ZipFile.OpenRead(zipFile);
        var entries = zip.Entries
            .Where(e => !e.FullName.EndsWith('/'))
            .Select(e => (Relative: e.FullName.Replace('\\', '/'), Entry: e))
            .OrderBy(e => e.Relative, StringComparer.Ordinal)
            .Select(e => (e.Relative, e.Entry.Length, (Func<Stream>)e.Entry.Open));
        return Hash(entries);
    }

    private static string Hash(IEnumerable<(string Relative, string Full)> files) =>
        Hash(files.Select(f => (f.Relative, new FileInfo(f.Full).Length,
            (Func<Stream>)(() => new FileStream(f.Full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))));

    private static string Hash(IEnumerable<(string Relative, long Length, Func<Stream> Open)> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        foreach (var (relative, length, open) in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(relative));
            hash.AppendData(new byte[] { 0 });
            hash.AppendData(BitConverter.GetBytes(length));
            using var stream = open();
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>Comprime la carpeta en <paramref name="zipFile"/>.</summary>
    public static void CreateZip(string directory, string zipFile, SaveFilter? filter = null)
    {
        using var zip = ZipFile.Open(zipFile, ZipArchiveMode.Create);
        foreach (var (relative, full) in ListFiles(directory, filter))
        {
            var entry = zip.CreateEntry(relative, CompressionLevel.Optimal);
            entry.LastWriteTime = File.GetLastWriteTime(full);
            using var source = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var target = entry.Open();
            source.CopyTo(target);
        }
    }

    /// <summary>
    /// Sustituye el contenido de <paramref name="directory"/> por el del zip.
    /// Primero extrae a una carpeta temporal (si el zip está dañado no se toca nada)
    /// y rechaza entradas que intenten salir de la carpeta ("zip slip").
    /// Con <paramref name="filter"/> solo se sustituyen los archivos del juego: los demás de la
    /// carpeta (partidas de otros juegos del mismo emulador) no se tocan, y una entrada del
    /// zip que no sea del juego cancela la restauración sin haber cambiado nada.
    /// </summary>
    public static void RestoreZip(string zipFile, string directory, string tempRoot, SaveFilter? filter = null)
    {
        var staging = Path.Combine(tempRoot, "restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var stagingRoot = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
            using (var zip = ZipFile.OpenRead(zipFile))
            {
                if (zip.Entries.Count > MaxRestoreEntries ||
                    zip.Entries.Sum(e => e.Length) > MaxRestoreBytes)
                    throw new InvalidDataException(L.T("La copia es demasiado grande para ser una carpeta de partidas."));
                foreach (var entry in zip.Entries)
                {
                    var relative = entry.FullName.Replace('\\', '/');
                    if (relative.EndsWith('/')) continue; // carpeta
                    if (filter != null && !filter.Matches(relative))
                        throw new InvalidDataException(L.T($"La copia tiene un archivo que no es de este juego: {entry.FullName}"));
                    var target = Path.GetFullPath(Path.Combine(staging, relative));
                    if (!target.StartsWith(stagingRoot, StringComparison.Ordinal))
                        throw new InvalidDataException(L.T($"Entrada no válida en el zip: {entry.FullName}"));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    entry.ExtractToFile(target, overwrite: true);
                }
            }

            Directory.CreateDirectory(directory);
            // Antes de tocar nada: si algún archivo tuviera que pasar por un enlace simbólico
            // de la carpeta, se cancela sin haber borrado ni escrito nada
            foreach (var entry in Directory.EnumerateFileSystemEntries(staging, "*", SearchOption.AllDirectories))
                if (PassesThroughLink(directory, Path.Combine(directory, Path.GetRelativePath(staging, entry))))
                    throw new InvalidDataException(
                        L.T($"No se puede restaurar {Path.GetRelativePath(staging, entry)}: en la carpeta hay un enlace simbólico en su lugar."));
            if (filter == null) ClearDirectory(directory);
            else ClearMatching(directory, filter);
            CopyDirectory(staging, directory);
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); } catch { /* temporal */ }
        }
    }

    /// <summary>
    /// Vacía la carpeta salvo los enlaces simbólicos (no se subieron, así que tampoco se
    /// borran ni se sigue lo que hay detrás de ellos).
    /// </summary>
    private static void ClearDirectory(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory))
            if (!IsLink(file)) File.Delete(file);
        foreach (var sub in Directory.EnumerateDirectories(directory))
        {
            if (IsLink(sub)) continue;
            ClearDirectory(sub);
            if (!Directory.EnumerateFileSystemEntries(sub).Any())
                Directory.Delete(sub);
        }
    }

    /// <summary>Borra solo los archivos del juego (sin seguir enlaces simbólicos); las carpetas se quedan.</summary>
    private static void ClearMatching(string directory, SaveFilter filter)
    {
        foreach (var (_, full) in ListFiles(directory, filter))
            if (!PassesThroughLink(directory, full)) File.Delete(full);
    }

    private static bool PassesThroughLink(string root, string path)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        for (var p = Path.GetFullPath(path); p.Length > rootFull.Length; p = Path.GetDirectoryName(p)!)
            if ((File.Exists(p) || Directory.Exists(p)) && IsLink(p)) return true;
        return false;
    }

    private static bool IsLink(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static void CopyDirectory(string source, string target)
    {
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(target, Path.GetRelativePath(source, dir));
            if (PassesThroughLink(target, dest))
                throw new InvalidDataException(L.T($"No se restaura {Path.GetRelativePath(source, dir)}: pasa por un enlace simbólico."));
            Directory.CreateDirectory(dest);
        }
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(target, Path.GetRelativePath(source, file));
            // Nunca se escribe a través de un enlace simbólico que haya en la carpeta:
            // acabaría fuera de ella
            if (PassesThroughLink(target, dest))
                throw new InvalidDataException(L.T($"No se restaura {Path.GetRelativePath(source, file)}: pasa por un enlace simbólico."));
            File.Copy(file, dest, overwrite: true);
            File.SetLastWriteTime(dest, File.GetLastWriteTime(file));
        }
    }
}
