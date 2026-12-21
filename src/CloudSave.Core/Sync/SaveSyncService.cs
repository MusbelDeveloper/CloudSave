using CloudSave.Core.Configuration;
using CloudSave.Core.Data;
using CloudSave.Core.Models;
using CloudSave.Core.Services;
using Microsoft.EntityFrameworkCore;
using CloudSave.Core.Localization;

namespace CloudSave.Core.Sync;

public enum SyncOutcome { UpToDate, Uploaded, Downloaded, Skipped, NothingToSync }

public enum ConflictChoice { UploadLocal, DownloadRemote, Skip }

/// <summary>Las partidas cambiaron en este equipo y en la nube desde la última sincronización.</summary>
public sealed record SyncConflict(string GameName, string LocalPath, RemoteBackup Remote, bool HasHistory);

public sealed record SyncReport(long GameId, string GameName, SyncOutcome Outcome, string Message);

/// <summary>
/// Sincroniza la carpeta de partidas de cada juego con su carpeta en la nube.
///
/// Cada subida es un .zip con la huella (SHA-256) de su contenido. Comparando la huella
/// local, la del último zip y la de la última sincronización en este equipo se decide:
///   - solo ha cambiado lo local → subir
///   - solo ha cambiado la nube  → descargar (antes se hace copia local)
///   - han cambiado las dos      → conflicto: decide el usuario
/// </summary>
public sealed class SaveSyncService
{
    private readonly ISaveRemote _remote;
    private readonly SyncStateStore _state;
    private readonly SyncOptions _options;
    private readonly Func<CloudSaveDbContext> _dbFactory;
    private readonly string _workDir;
    private readonly string _backupDir;

    public SaveSyncService(ISaveRemote remote, SyncStateStore state, SyncOptions options,
        Func<CloudSaveDbContext>? dbFactory = null, string? workDir = null, string? backupDir = null)
    {
        _remote = remote;
        _state = state;
        _options = options;
        _dbFactory = dbFactory ?? (() => new CloudSaveDbContext());
        _workDir = workDir ?? Path.Combine(AppPaths.CacheDir, "sync");
        _backupDir = backupDir ?? Path.Combine(AppPaths.DataDir, "backups");
    }

    /// <summary>Dónde se registra el resultado de cada sincronización (lo lee la interfaz).</summary>
    public SyncStatusStore? Status { get; init; }

    /// <summary>Archivo de bloqueo compartido por la interfaz y el servicio.</summary>
    public string? LockFile { get; init; }

    /// <summary>Cuánto esperar si el otro proceso está sincronizando.</summary>
    public TimeSpan LockTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Quién sincroniza: "gui" o "worker".</summary>
    public string Source { get; init; } = "gui";

    /// <summary>
    /// Ejecuta una operación con el bloqueo entre procesos y registra su resultado.
    /// </summary>
    private async Task<SyncReport> GuardedAsync(long gameId, CancellationToken ct, Func<Task<SyncReport>> operation)
    {
        using var _ = await SyncLock.AcquireAsync(LockFile ?? Path.Combine(AppPaths.DataDir, "sync.lock"), LockTimeout, ct);
        try
        {
            var report = await operation();
            var kind = report.Outcome == SyncOutcome.Skipped ? SyncStatusKind.Conflict : SyncStatusKind.Ok;
            Status?.Set(gameId, kind, report.Message, Source);
            return report;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status?.Set(gameId, SyncStatusKind.Error, e.Message, Source);
            throw;
        }
    }

    /// <summary>Sincroniza un juego. <paramref name="resolveConflict"/> decide si hay conflicto.</summary>
    public Task<SyncReport> SyncAsync(long gameId,
        Func<SyncConflict, Task<ConflictChoice>> resolveConflict, CancellationToken ct = default) =>
        GuardedAsync(gameId, ct, () => SyncCoreAsync(gameId, resolveConflict, ct));

    private async Task<SyncReport> SyncCoreAsync(long gameId,
        Func<SyncConflict, Task<ConflictChoice>> resolveConflict, CancellationToken ct)
    {
        var (game, folderId, savePath, filter) = await LoadGameAsync(gameId, ct);

        var localHash = await Task.Run(() => SaveArchive.ComputeHash(savePath, filter), ct);
        var localEmpty = localHash == SaveArchive.EmptyHash;
        var remote = await GetLatestAsync(folderId, ct);
        var state = _state.Get(gameId);

        if (remote == null)
        {
            return localEmpty
                ? Report(game, SyncOutcome.NothingToSync, L.T("No hay partidas ni en local ni en la nube."))
                : await UploadCoreAsync(game, folderId, savePath, filter, ct);
        }

        if (localHash == remote.Hash)
        {
            _state.Set(gameId, new GameSyncState
            {
                Hash = localHash, RemoteFileId = remote.Id, SyncedAtUtc = DateTime.UtcNow,
                Stamp = SaveStamp.Compute(savePath, filter),
            });
            return Report(game, SyncOutcome.UpToDate, L.T("Ya está sincronizado."));
        }

        // Sin partidas locales: no hay nada que perder, se descarga
        if (localEmpty)
            return await DownloadCoreAsync(game, savePath, filter, remote, ct);

        if (state != null)
        {
            var localChanged = localHash != state.Hash;
            var remoteChanged = remote.Hash != state.Hash;
            if (localChanged && !remoteChanged)
                return await UploadCoreAsync(game, folderId, savePath, filter, ct);
            if (!localChanged && remoteChanged)
                return await DownloadCoreAsync(game, savePath, filter, remote, ct);
        }

        // Cambiaron las dos (o es la primera vez en este equipo y no coinciden)
        var choice = await resolveConflict(new SyncConflict(game.Name, savePath, remote, state != null));
        return choice switch
        {
            ConflictChoice.UploadLocal => await UploadCoreAsync(game, folderId, savePath, filter, ct),
            ConflictChoice.DownloadRemote => await DownloadCoreAsync(game, savePath, filter, remote, ct),
            _ => Report(game, SyncOutcome.Skipped, L.T("Conflicto sin resolver: no se ha hecho nada.")),
        };
    }

    /// <summary>Sube las partidas locales aunque la nube tenga algo más nuevo.</summary>
    public Task<SyncReport> ForceUploadAsync(long gameId, CancellationToken ct = default) =>
        GuardedAsync(gameId, ct, () => ForceUploadCoreAsync(gameId, ct));

    private async Task<SyncReport> ForceUploadCoreAsync(long gameId, CancellationToken ct)
    {
        var (game, folderId, savePath, filter) = await LoadGameAsync(gameId, ct);
        if (SaveArchive.ListFiles(savePath, filter).Count == 0)
            throw new CloudSaveException(L.T($"La carpeta de partidas de \"{game.Name}\" está vacía."));
        return await UploadCoreAsync(game, folderId, savePath, filter, ct);
    }

    /// <summary>Sustituye las partidas locales por la última copia de la nube.</summary>
    public Task<SyncReport> ForceDownloadAsync(long gameId, CancellationToken ct = default) =>
        GuardedAsync(gameId, ct, () => ForceDownloadCoreAsync(gameId, ct));

    private async Task<SyncReport> ForceDownloadCoreAsync(long gameId, CancellationToken ct)
    {
        var (game, folderId, savePath, filter) = await LoadGameAsync(gameId, ct);
        var remote = await GetLatestAsync(folderId, ct)
                     ?? throw new CloudSaveException(L.T($"No hay ninguna copia de \"{game.Name}\" en la nube."));
        return await DownloadCoreAsync(game, savePath, filter, remote, ct);
    }

    /// <summary>Copias de un juego guardadas en la nube, de la más reciente a la más antigua.</summary>
    public async Task<IReadOnlyList<RemoteBackup>> ListVersionsAsync(long gameId, CancellationToken ct = default)
    {
        var (_, folderId, _, _) = await LoadGameAsync(gameId, ct);
        return (await _remote.ListAsync(folderId, ct)).OrderByDescending(b => b.CreatedUtc).ToList();
    }

    /// <summary>
    /// Vuelve a una copia de la nube. Si no es la más reciente, después de ponerla en este PC
    /// se sube como la más reciente: así la sincronización no la vuelve a sustituir y los
    /// otros PCs también la usan. Antes se guarda una copia local de las partidas actuales.
    /// </summary>
    public Task<SyncReport> RestoreVersionAsync(long gameId, string backupId, CancellationToken ct = default) =>
        GuardedAsync(gameId, ct, () => RestoreVersionCoreAsync(gameId, backupId, ct));

    private async Task<SyncReport> RestoreVersionCoreAsync(long gameId, string backupId, CancellationToken ct)
    {
        var (game, folderId, savePath, filter) = await LoadGameAsync(gameId, ct);
        var all = await _remote.ListAsync(folderId, ct);
        var chosen = all.FirstOrDefault(b => b.Id == backupId)
                     ?? throw new CloudSaveException(L.T("Esa copia ya no está en la nube (puede que se haya borrado por antigua)."));
        var latest = all.OrderByDescending(b => b.CreatedUtc).First();

        var downloaded = await DownloadCoreAsync(game, savePath, filter, chosen, ct);
        if (chosen.Id == latest.Id) return downloaded;

        await UploadCoreAsync(game, folderId, savePath, filter, ct);
        var when = chosen.CreatedUtc.ToLocalTime().ToString("g");
        return Report(game, SyncOutcome.Downloaded,
            L.T($"Restaurada la copia del {when} y subida como la más reciente, para que tus otros PCs también la usen."));
    }

    /// <summary>
    /// ¿Han cambiado las partidas locales desde la última sincronización? Solo mira fechas y
    /// tamaños (SaveStamp), no el contenido: es lo bastante barato para hacerlo a menudo.
    /// null si nunca se ha sincronizado en este equipo o la carpeta no es de este sistema.
    /// </summary>
    public bool? HasLocalChanges(Videogame game) => CompareStamps(game) is { } s ? s.Current != s.Synced : null;

    /// <summary>
    /// Sello de las partidas locales si han cambiado desde la última sincronización, o null si
    /// no han cambiado (o no se sabe, ver <see cref="HasLocalChanges"/>).
    /// </summary>
    public string? ChangedStamp(Videogame game) =>
        CompareStamps(game) is { } s && s.Current != s.Synced ? s.Current : null;

    private (string Current, string Synced)? CompareStamps(Videogame game)
    {
        var state = _state.Get(game.Id);
        if (state?.Stamp == null || string.IsNullOrWhiteSpace(game.PathSave)) return null;
        var path = ExpandPath(game.PathSave);
        if (LooksLikeOtherOs(path)) return null;
        SaveFilter? filter;
        try { filter = SaveFilter.Parse(game.FileFilter); }
        catch (ArgumentException) { return null; }
        return (SaveStamp.Compute(path, filter), state.Stamp);
    }

    /// <summary>Olvida el estado de sincronización (al borrar el juego).</summary>
    public void Forget(long gameId)
    {
        _state.Remove(gameId);
        Status?.Remove(gameId);
    }

    private async Task<SyncReport> UploadCoreAsync(Videogame game, string folderId, string savePath, SaveFilter? filter, CancellationToken ct)
    {
        Directory.CreateDirectory(_workDir);
        var now = DateTime.UtcNow;
        var name = $"{now:yyyyMMdd-HHmmss}_{SafeMachineName()}.zip";
        var zipPath = Path.Combine(_workDir, Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            // La huella se calcula del zip, no de la carpeta: es exactamente lo que se sube
            // aunque el juego modifique algún archivo mientras tanto.
            // El sello se toma antes de comprimir: si el juego escribe mientras tanto, el cambio
            // se verá como pendiente en vez de perderse
            var (hash, stamp) = await Task.Run(() =>
            {
                var before = SaveStamp.Compute(savePath, filter);
                SaveArchive.CreateZip(savePath, zipPath, filter);
                return (SaveArchive.ComputeZipHash(zipPath), before);
            }, ct);

            var props = new Dictionary<string, string>
            {
                [DriveSaveRemote.HashKey] = hash,
                [DriveSaveRemote.CreatedKey] = now.ToString("O"),
                [DriveSaveRemote.MachineKey] = Environment.MachineName,
            };
            if (filter != null) props[DriveSaveRemote.PartialKey] = "1";
            var fileId = await _remote.UploadAsync(folderId, zipPath, name, props, ct);

            _state.Set(game.Id, new GameSyncState { Hash = hash, RemoteFileId = fileId, SyncedAtUtc = now, Stamp = stamp });
            await MarkUploadedAsync(game.Id, now.ToLocalTime(), ct);
            await PruneRemoteAsync(folderId, ct);
            return Report(game, SyncOutcome.Uploaded, L.T("Partidas subidas."));
        }
        finally
        {
            TryDelete(zipPath);
        }
    }

    private async Task<SyncReport> DownloadCoreAsync(Videogame game, string savePath, SaveFilter? filter, RemoteBackup remote, CancellationToken ct)
    {
        // Una copia con solo algunos archivos de la carpeta (de un emulador) restaurada sin
        // filtro vaciaría las partidas de los demás juegos
        if (remote.Partial && filter == null)
            throw new CloudSaveException(
                L.T($"La copia de \"{game.Name}\" solo tiene algunos archivos de la carpeta del emulador. Edita el juego y pon los mismos «Archivos del juego» que en tu otro PC; si no, se borrarían las partidas de otros juegos."));
        Directory.CreateDirectory(_workDir);
        var zipPath = Path.Combine(_workDir, Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await _remote.DownloadAsync(remote.Id, zipPath, ct);

            await Task.Run(() =>
            {
                if (SaveArchive.ComputeZipHash(zipPath) != remote.Hash)
                    throw new CloudSaveException(L.T($"La copia descargada de \"{game.Name}\" está dañada; no se ha tocado nada."));

                BackupLocal(game.Id, savePath, filter);
                SaveArchive.RestoreZip(zipPath, savePath, _workDir, filter);
            }, ct);

            _state.Set(game.Id, new GameSyncState
            {
                Hash = remote.Hash, RemoteFileId = remote.Id, SyncedAtUtc = DateTime.UtcNow,
                Stamp = SaveStamp.Compute(savePath, filter),
            });
            var from = string.IsNullOrEmpty(remote.Machine) ? "" : L.T($" (subidas desde {remote.Machine})");
            return Report(game, SyncOutcome.Downloaded, L.T($"Partidas descargadas{from}."));
        }
        finally
        {
            TryDelete(zipPath);
        }
    }

    /// <summary>Copia de seguridad local antes de sobrescribir. Guarda las últimas N.</summary>
    private void BackupLocal(long gameId, string savePath, SaveFilter? filter)
    {
        if (SaveArchive.ListFiles(savePath, filter).Count == 0) return;

        var dir = Path.Combine(_backupDir, gameId.ToString());
        Directory.CreateDirectory(dir);
        SaveArchive.CreateZip(savePath, Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}.zip"), filter);

        foreach (var old in Directory.GetFiles(dir, "*.zip").OrderByDescending(f => f, StringComparer.Ordinal)
                     .Skip(Math.Max(1, _options.KeepLocalBackups)))
            TryDelete(old);
    }

    /// <summary>Borra de la nube las copias más antiguas, dejando las últimas N.</summary>
    private async Task PruneRemoteAsync(string folderId, CancellationToken ct)
    {
        try
        {
            var all = await _remote.ListAsync(folderId, ct);
            foreach (var old in all.OrderByDescending(b => b.CreatedUtc).Skip(Math.Max(1, _options.KeepVersions)))
                await _remote.DeleteAsync(old.Id, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Limpiar versiones viejas no es crítico: se reintenta en la próxima subida
        }
    }

    private async Task<RemoteBackup?> GetLatestAsync(string folderId, CancellationToken ct) =>
        (await _remote.ListAsync(folderId, ct)).OrderByDescending(b => b.CreatedUtc).FirstOrDefault();

    private async Task<(Videogame Game, string FolderId, string SavePath, SaveFilter? Filter)> LoadGameAsync(long gameId, CancellationToken ct)
    {
        await using var db = _dbFactory();
        var game = await db.Videogames.AsNoTracking().Include(g => g.Folder).FirstOrDefaultAsync(g => g.Id == gameId, ct)
                   ?? throw new CloudSaveException("El juego ya no existe.");

        if (game.Folder == null || string.IsNullOrEmpty(game.Folder.DriveId))
            throw new CloudSaveException(L.T($"\"{game.Name}\" no tiene carpeta en la nube."));
        if (string.IsNullOrWhiteSpace(game.PathSave))
            throw new CloudSaveException(L.T($"\"{game.Name}\" no tiene carpeta de partidas."));

        var savePath = ExpandPath(game.PathSave);
        if (LooksLikeOtherOs(savePath))
            throw new CloudSaveException(
                L.T($"La carpeta de partidas de \"{game.Name}\" es de otro sistema:\n{game.PathSave}\nEdita el juego y elige la carpeta de este equipo."));
        // También aquí (no solo al guardar el juego): protege bases de datos de versiones
        // anteriores y el servicio en segundo plano
        if (SavePathGuard.Check(savePath) is { } problem)
            throw new CloudSaveException($"\"{game.Name}\": {problem}");

        SaveFilter? filter;
        try
        {
            filter = SaveFilter.Parse(game.FileFilter);
        }
        catch (ArgumentException e)
        {
            throw new CloudSaveException($"\"{game.Name}\": {e.Message}");
        }
        return (game, game.Folder.DriveId, savePath, filter);
    }

    private async Task MarkUploadedAsync(long gameId, DateTime when, CancellationToken ct)
    {
        await using var db = _dbFactory();
        await db.Videogames.Where(g => g.Id == gameId)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.UploadDate, when).SetProperty(g => g.Upload, true), ct);
    }

    /// <summary>Permite "~" y variables de entorno en la ruta (p. ej. ~/.local/share/juego).</summary>
    public static string ExpandPath(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path.Trim());
        if (path == "~" || path.StartsWith("~/"))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.TrimStart('~', '/'));
        return path;
    }

    /// <summary>Una ruta "C:\..." en Linux, o "/home/..." en Windows, no es de este equipo.</summary>
    public static bool LooksLikeOtherOs(string path) =>
        OperatingSystem.IsWindows()
            ? path.StartsWith('/')
            : path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':';

    private static string SafeMachineName() =>
        string.Concat(Environment.MachineName.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_'));

    private static SyncReport Report(Videogame game, SyncOutcome outcome, string message) =>
        new(game.Id, game.Name, outcome, message);

    private static void TryDelete(string file)
    {
        try { if (File.Exists(file)) File.Delete(file); } catch { /* temporal */ }
    }
}
