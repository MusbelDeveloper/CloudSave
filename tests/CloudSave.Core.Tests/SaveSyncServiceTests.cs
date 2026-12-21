using System.IO.Compression;
using CloudSave.Core.Configuration;
using CloudSave.Core.Data;
using CloudSave.Core.Models;
using CloudSave.Core.Services;
using CloudSave.Core.Sync;
using Microsoft.EntityFrameworkCore;

namespace CloudSave.Core.Tests;

/// <summary>"Nube" en memoria: guarda los zip en una carpeta temporal.</summary>
internal sealed class FakeRemote(string dir) : ISaveRemote
{
    private readonly Dictionary<string, (string Folder, RemoteBackup Backup, string Path)> _files = new();
    private int _next;

    public int Count(string folder) => _files.Values.Count(f => f.Folder == folder);

    public Task<IReadOnlyList<RemoteBackup>> ListAsync(string folderId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RemoteBackup>>(_files.Values.Where(f => f.Folder == folderId).Select(f => f.Backup).ToList());

    public Task<string> UploadAsync(string folderId, string zipPath, string name, IDictionary<string, string> props, CancellationToken ct)
    {
        var id = "file" + ++_next;
        var stored = Path.Combine(dir, id + ".zip");
        File.Copy(zipPath, stored);
        // Fechas estrictamente crecientes aunque dos subidas caigan en el mismo milisegundo
        var created = DateTime.Parse(props[DriveSaveRemote.CreatedKey], null, System.Globalization.DateTimeStyles.RoundtripKind)
            .ToUniversalTime().AddTicks(_next);
        _files[id] = (folderId, new RemoteBackup(id, name, props[DriveSaveRemote.HashKey], created, props[DriveSaveRemote.MachineKey],
            props.TryGetValue(DriveSaveRemote.PartialKey, out var partial) && partial == "1"), stored);
        return Task.FromResult(id);
    }

    public Task DownloadAsync(string fileId, string targetPath, CancellationToken ct)
    {
        File.Copy(_files[fileId].Path, targetPath, overwrite: true);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string fileId, CancellationToken ct)
    {
        File.Delete(_files[fileId].Path);
        _files.Remove(fileId);
        return Task.CompletedTask;
    }

    /// <summary>Simula una copia dañada en la nube.</summary>
    public void Corrupt(string fileId) => File.WriteAllText(_files[fileId].Path, "esto no es un zip");
}

/// <summary>Un "equipo": su propia base de datos, carpeta de partidas y estado de sincronización.</summary>
internal sealed class Machine
{
    public required string SavePath { get; init; }
    public required string BackupDir { get; init; }
    public required string DbFile { get; init; }
    public required SaveSyncService Sync { get; init; }
    public required SyncStatusStore Status { get; init; }
    public long GameId { get; set; }

    public CloudSaveDbContext Db() => new(DbFile);

    public void Write(string relative, string content)
    {
        var path = Path.Combine(SavePath, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public string Read(string relative) => File.ReadAllText(Path.Combine(SavePath, relative));
}

public sealed class SaveSyncServiceTests : IDisposable
{
    private const string DriveFolder = "drive-folder-elden-ring";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cloudsave-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeRemote _remote;
    private readonly SyncOptions _options = new() { KeepVersions = 3, KeepLocalBackups = 2 };

    public SaveSyncServiceTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "remote"));
        _remote = new FakeRemote(Path.Combine(_root, "remote"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static Task<ConflictChoice> NoConflictExpected(SyncConflict c) =>
        throw new Xunit.Sdk.XunitException("No se esperaba un conflicto");

    private Machine NewMachine(string name, string? pathSave = null)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        var dbFile = Path.Combine(dir, "CloudSave.db");
        var savePath = Path.Combine(dir, "saves");
        var status = new SyncStatusStore(Path.Combine(dir, "sync-status.json"), Path.Combine(dir, "worker.heartbeat"));
        var machine = new Machine
        {
            Status = status,
            SavePath = savePath,
            BackupDir = Path.Combine(dir, "backups"),
            DbFile = dbFile,
            Sync = new SaveSyncService(_remote, new SyncStateStore(Path.Combine(dir, "sync-state.json")), _options,
                () => new CloudSaveDbContext(dbFile), Path.Combine(dir, "work"), Path.Combine(dir, "backups"))
            {
                Status = status,
                LockFile = Path.Combine(dir, "sync.lock"),
                LockTimeout = TimeSpan.FromMilliseconds(500),
            },
        };

        using var db = machine.Db();
        db.Database.EnsureCreated();
        var game = new Videogame
        {
            Name = "Elden Ring", Path = "/games/er", PathSave = pathSave ?? savePath, Created = DateTime.Now,
            Folder = new DriveFolder { Name = "Elden Ring", DriveId = DriveFolder, ParentId = 1 },
        };
        db.Videogames.Add(game);
        db.SaveChanges();
        machine.GameId = game.Id;
        return machine;
    }

    [Fact]
    public void Hash_of_folder_and_of_its_zip_match_and_ignore_dates()
    {
        var m = NewMachine("pc");
        m.Write("slot1.sav", "nivel 10");
        m.Write("sub/dir/slot2.sav", "nivel 20");
        var zip = Path.Combine(_root, "x.zip");
        SaveArchive.CreateZip(m.SavePath, zip);

        var before = SaveArchive.ComputeHash(m.SavePath);
        Assert.Equal(before, SaveArchive.ComputeZipHash(zip));

        File.SetLastWriteTime(Path.Combine(m.SavePath, "slot1.sav"), DateTime.Now.AddDays(-3));
        Assert.Equal(before, SaveArchive.ComputeHash(m.SavePath));

        m.Write("slot1.sav", "nivel 11");
        Assert.NotEqual(before, SaveArchive.ComputeHash(m.SavePath));
    }

    [Fact]
    public async Task First_sync_uploads_then_is_up_to_date_and_marks_the_game()
    {
        var m = NewMachine("pc");
        m.Write("slot1.sav", "nivel 10");

        Assert.Equal(SyncOutcome.Uploaded, (await m.Sync.SyncAsync(m.GameId, NoConflictExpected)).Outcome);
        Assert.Equal(SyncOutcome.UpToDate, (await m.Sync.SyncAsync(m.GameId, NoConflictExpected)).Outcome);
        Assert.Equal(1, _remote.Count(DriveFolder));

        await using var db = m.Db();
        var game = await db.Videogames.SingleAsync();
        Assert.True(game.Upload);
        Assert.NotNull(game.UploadDate);
    }

    [Fact]
    public async Task Restoring_an_old_version_brings_it_back_everywhere()
    {
        var a = NewMachine("a");
        var b = NewMachine("b");
        a.Write("slot1.sav", "nivel 10");
        await a.Sync.SyncAsync(a.GameId, NoConflictExpected);
        a.Write("slot1.sav", "nivel 11 (partida estropeada)");
        await a.Sync.SyncAsync(a.GameId, NoConflictExpected);

        var versions = await a.Sync.ListVersionsAsync(a.GameId);
        Assert.Equal(2, versions.Count);
        Assert.True(versions[0].CreatedUtc > versions[1].CreatedUtc); // la más reciente primero

        await a.Sync.RestoreVersionAsync(a.GameId, versions[1].Id);

        Assert.Equal("nivel 10", a.Read("slot1.sav"));
        // Se subió como la más reciente: la sincronización ya no la sustituye...
        Assert.Equal(SyncOutcome.UpToDate, (await a.Sync.SyncAsync(a.GameId, NoConflictExpected)).Outcome);
        Assert.Equal("nivel 10", a.Read("slot1.sav"));
        // ...y el otro PC la recibe
        Assert.Equal(SyncOutcome.Downloaded, (await b.Sync.SyncAsync(b.GameId, NoConflictExpected)).Outcome);
        Assert.Equal("nivel 10", b.Read("slot1.sav"));
        // Lo que había antes de restaurar se guardó en una copia local
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(a.BackupDir, a.GameId.ToString()), "*.zip"));
    }

    [Fact]
    public async Task Restoring_the_latest_version_just_downloads_it()
    {
        var a = NewMachine("a");
        a.Write("slot1.sav", "nivel 10");
        await a.Sync.SyncAsync(a.GameId, NoConflictExpected);
        a.Write("slot1.sav", "cambio local sin subir");

        var latest = (await a.Sync.ListVersionsAsync(a.GameId))[0];
        await a.Sync.RestoreVersionAsync(a.GameId, latest.Id);

        Assert.Equal("nivel 10", a.Read("slot1.sav"));
        Assert.Equal(1, _remote.Count(DriveFolder)); // no se subió nada nuevo
    }

    [Fact]
    public async Task Nothing_to_sync_when_both_sides_are_empty()
    {
        var m = NewMachine("pc");
        Assert.Equal(SyncOutcome.NothingToSync, (await m.Sync.SyncAsync(m.GameId, NoConflictExpected)).Outcome);
    }

    [Fact]
    public async Task Changes_travel_between_two_machines_without_conflicts()
    {
        var linux = NewMachine("linux");
        var windows = NewMachine("windows");

        linux.Write("slot1.sav", "nivel 10");
        linux.Write("cfg/options.ini", "vsync=1");
        Assert.Equal(SyncOutcome.Uploaded, (await linux.Sync.SyncAsync(linux.GameId, NoConflictExpected)).Outcome);

        // El otro equipo no tiene partidas: las descarga (con subcarpetas)
        Assert.Equal(SyncOutcome.Downloaded, (await windows.Sync.SyncAsync(windows.GameId, NoConflictExpected)).Outcome);
        Assert.Equal("nivel 10", windows.Read("slot1.sav"));
        Assert.Equal("vsync=1", windows.Read("cfg/options.ini"));

        // Juega en Windows y sube
        windows.Write("slot1.sav", "nivel 25");
        Assert.Equal(SyncOutcome.Uploaded, (await windows.Sync.SyncAsync(windows.GameId, NoConflictExpected)).Outcome);

        // Linux no había tocado nada: descarga, y guarda copia local de lo que tenía
        Assert.Equal(SyncOutcome.Downloaded, (await linux.Sync.SyncAsync(linux.GameId, NoConflictExpected)).Outcome);
        Assert.Equal("nivel 25", linux.Read("slot1.sav"));
        var backup = Assert.Single(Directory.GetFiles(Path.Combine(linux.BackupDir, linux.GameId.ToString())));
        using (var zip = ZipFile.OpenRead(backup))
        using (var reader = new StreamReader(zip.GetEntry("slot1.sav")!.Open()))
            Assert.Equal("nivel 10", reader.ReadToEnd());

        Assert.Equal(SyncOutcome.UpToDate, (await linux.Sync.SyncAsync(linux.GameId, NoConflictExpected)).Outcome);
        Assert.Equal(SyncOutcome.UpToDate, (await windows.Sync.SyncAsync(windows.GameId, NoConflictExpected)).Outcome);
    }

    [Fact]
    public async Task Download_removes_files_that_no_longer_exist_in_the_cloud()
    {
        var a = NewMachine("a");
        var b = NewMachine("b");
        a.Write("slot1.sav", "1");
        a.Write("slot2.sav", "2");
        await a.Sync.SyncAsync(a.GameId, NoConflictExpected);
        await b.Sync.SyncAsync(b.GameId, NoConflictExpected);

        File.Delete(Path.Combine(a.SavePath, "slot2.sav"));
        await a.Sync.SyncAsync(a.GameId, NoConflictExpected);
        Assert.Equal(SyncOutcome.Downloaded, (await b.Sync.SyncAsync(b.GameId, NoConflictExpected)).Outcome);
        Assert.False(File.Exists(Path.Combine(b.SavePath, "slot2.sav")));
    }

    [Theory]
    [InlineData(ConflictChoice.Skip, "local", SyncOutcome.Skipped)]
    [InlineData(ConflictChoice.UploadLocal, "local", SyncOutcome.Uploaded)]
    [InlineData(ConflictChoice.DownloadRemote, "remoto", SyncOutcome.Downloaded)]
    public async Task Both_sides_changed_asks_the_user(ConflictChoice choice, string expectedContent, SyncOutcome expected)
    {
        var a = NewMachine("a");
        var b = NewMachine("b");
        a.Write("slot1.sav", "base");
        await a.Sync.SyncAsync(a.GameId, NoConflictExpected);
        await b.Sync.SyncAsync(b.GameId, NoConflictExpected);

        b.Write("slot1.sav", "remoto");
        await b.Sync.SyncAsync(b.GameId, NoConflictExpected);
        a.Write("slot1.sav", "local");

        SyncConflict? seen = null;
        var report = await a.Sync.SyncAsync(a.GameId, c => { seen = c; return Task.FromResult(choice); });

        Assert.NotNull(seen);
        Assert.True(seen!.HasHistory);
        Assert.Equal(expected, report.Outcome);
        Assert.Equal(expectedContent, a.Read("slot1.sav"));

        // El estado compartido refleja si el conflicto quedó pendiente
        var expectedKind = choice == ConflictChoice.Skip ? SyncStatusKind.Conflict : SyncStatusKind.Ok;
        Assert.Equal(expectedKind, a.Status.Get(a.GameId)!.Kind);
    }

    [Fact]
    public async Task First_sync_on_a_machine_with_different_saves_is_a_conflict()
    {
        var a = NewMachine("a");
        var b = NewMachine("b");
        a.Write("slot1.sav", "de a");
        await a.Sync.SyncAsync(a.GameId, NoConflictExpected);
        b.Write("slot1.sav", "de b");

        SyncConflict? seen = null;
        await b.Sync.SyncAsync(b.GameId, c => { seen = c; return Task.FromResult(ConflictChoice.Skip); });
        Assert.NotNull(seen);
        Assert.False(seen!.HasHistory);
        Assert.Equal("de b", b.Read("slot1.sav"));
    }

    [Fact]
    public async Task Old_versions_are_pruned_in_the_cloud()
    {
        var m = NewMachine("pc");
        for (var i = 0; i < 6; i++)
        {
            m.Write("slot1.sav", "nivel " + i);
            await m.Sync.ForceUploadAsync(m.GameId);
        }
        Assert.Equal(_options.KeepVersions, _remote.Count(DriveFolder));

        // Y lo que queda es lo más nuevo
        var other = NewMachine("other");
        await other.Sync.ForceDownloadAsync(other.GameId);
        Assert.Equal("nivel 5", other.Read("slot1.sav"));
    }

    [Fact]
    public async Task Corrupted_download_does_not_touch_local_saves()
    {
        var a = NewMachine("a");
        var b = NewMachine("b");
        a.Write("slot1.sav", "nube");
        await a.Sync.SyncAsync(a.GameId, NoConflictExpected);
        b.Write("slot1.sav", "mio");

        var latest = (await _remote.ListAsync(DriveFolder, default)).Single();
        _remote.Corrupt(latest.Id);

        await Assert.ThrowsAnyAsync<Exception>(() => b.Sync.ForceDownloadAsync(b.GameId));
        Assert.Equal("mio", b.Read("slot1.sav"));
    }

    [Fact]
    public void Zip_with_path_traversal_is_rejected()
    {
        var zipFile = Path.Combine(_root, "evil.zip");
        using (var zip = ZipFile.Open(zipFile, ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("../../escapado.txt").Open()))
            w.Write("x");

        var target = Path.Combine(_root, "target");
        Directory.CreateDirectory(Path.Combine(_root, "tmp"));
        Assert.Throws<InvalidDataException>(() => SaveArchive.RestoreZip(zipFile, target, Path.Combine(_root, "tmp")));
        Assert.False(File.Exists(Path.Combine(_root, "escapado.txt")));
    }

    [Fact]
    public async Task Path_from_another_os_gives_a_clear_error()
    {
        var path = OperatingSystem.IsWindows() ? "/home/user/saves" : @"C:\Users\usr\Saved Games\EldenRing";
        var m = NewMachine("pc", pathSave: path);
        var e = await Assert.ThrowsAsync<CloudSaveException>(() => m.Sync.SyncAsync(m.GameId, NoConflictExpected));
        Assert.Contains("otro sistema", e.Message);
        Assert.Equal(SyncStatusKind.Error, m.Status.Get(m.GameId)!.Kind);
    }

    [Fact]
    public void Tilde_is_expanded_to_the_home_folder()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(Path.Combine(home, ".local/share/juego"), SaveSyncService.ExpandPath("~/.local/share/juego"));
    }

    [Fact]
    public async Task Sync_waits_for_the_other_process_and_gives_up_after_the_timeout()
    {
        var m = NewMachine("pc");
        m.Write("slot1.sav", "x");
        var lockFile = Path.Combine(_root, "pc", "sync.lock");

        // Otro "proceso" tiene el bloqueo: la sincronización no puede empezar
        using (await SyncLock.AcquireAsync(lockFile, TimeSpan.FromSeconds(1)))
            await Assert.ThrowsAsync<SyncBusyException>(() => m.Sync.SyncAsync(m.GameId, NoConflictExpected));

        // Liberado: ya funciona
        Assert.Equal(SyncOutcome.Uploaded, (await m.Sync.SyncAsync(m.GameId, NoConflictExpected)).Outcome);
    }

    [Fact]
    public async Task Sync_state_written_by_another_process_is_seen()
    {
        var file = Path.Combine(_root, "shared-state.json");
        var gui = new SyncStateStore(file);
        var worker = new SyncStateStore(file);
        Assert.Null(worker.Get(1));

        gui.Set(1, new GameSyncState { Hash = "aaa" });
        Assert.Equal("aaa", worker.Get(1)!.Hash);

        await Task.Delay(20); // marca de tiempo distinta
        gui.Set(1, new GameSyncState { Hash = "bbb" });
        Assert.Equal("bbb", worker.Get(1)!.Hash);
    }

    [Fact]
    public void Worker_heartbeat_tells_if_the_service_is_alive()
    {
        var status = new SyncStatusStore(Path.Combine(_root, "s.json"), Path.Combine(_root, "hb"));
        Assert.False(status.IsWorkerAlive(TimeSpan.FromMinutes(2)));
        status.TouchHeartbeat();
        Assert.True(status.IsWorkerAlive(TimeSpan.FromMinutes(2)));
    }
}

public sealed class ChangeTrackerTests
{
    [Fact]
    public void Game_is_due_only_after_the_quiet_period_and_only_once()
    {
        var t = new ChangeTracker();
        var start = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var quiet = TimeSpan.FromSeconds(60);

        t.MarkChanged(1, start);
        t.MarkChanged(1, start.AddSeconds(50)); // sigue escribiendo: se reinicia la espera
        Assert.Empty(t.TakeDue(start.AddSeconds(100), quiet));
        Assert.Equal(new long[] { 1 }, t.TakeDue(start.AddSeconds(110), quiet));
        Assert.Empty(t.TakeDue(start.AddSeconds(200), quiet));
    }

    [Fact]
    public void The_same_unsynced_stamp_is_only_reported_once()
    {
        var t = new ChangeTracker();
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var quiet = TimeSpan.FromSeconds(60);
        var synced = 0;

        // Conflicto sin resolver durante una hora: el sello sigue siendo distinto al sincronizado
        for (var minute = 0; minute < 60; minute++, now = now.AddMinutes(1))
        {
            t.MarkStamp(1, "1:10:100", now);
            synced += t.TakeDue(now, quiet).Count;
        }
        Assert.Equal(1, synced);

        // Las partidas vuelven a cambiar: se intenta otra vez
        t.MarkStamp(1, "1:12:200", now);
        Assert.Single(t.TakeDue(now.AddMinutes(1), quiet));

        // Se sincroniza (sin cambios) y más tarde vuelve un sello ya visto: cuenta de nuevo
        t.MarkStamp(1, null, now);
        t.MarkStamp(1, "1:12:200", now);
        Assert.Single(t.TakeDue(now.AddMinutes(1), quiet));
    }
}
