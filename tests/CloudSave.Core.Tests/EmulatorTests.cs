using System.Buffers.Binary;
using System.Text;
using CloudSave.Core.Configuration;
using CloudSave.Core.Data;
using CloudSave.Core.Emulators;
using CloudSave.Core.Models;
using CloudSave.Core.Services;
using CloudSave.Core.Sync;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CloudSave.Core.Tests;

public sealed class SaveFilterTests
{
    [Theory]
    [InlineData("Mcd001.ps2", "Mcd001.ps2", true)]
    [InlineData("Mcd001.ps2", "Mcd002.ps2", false)]
    [InlineData("Super Metroid (USA).*", "Super Metroid (USA).srm", true)]
    [InlineData("Super Metroid (USA).*", "Super Metroid (USA) [h].srm", false)]
    [InlineData("Super Metroid (USA).*", "Snes9x/Super Metroid (USA).srm", false)]
    [InlineData("ULUS10041*/**", "ULUS10041DATA00/DATA.BIN", true)]
    [InlineData("ULUS10041*/**", "ULUS10042DATA00/DATA.BIN", false)]
    [InlineData("Mcd001.ps2/**", "Mcd001.ps2/BASLUS-21386/save.dat", true)]
    [InlineData("a/**/b.sav", "a/b.sav", true)]
    [InlineData("a/**/b.sav", "a/x/y/b.sav", true)]
    [InlineData("*.SRM", "game.srm", true)]
    [InlineData("game.srm;game.rtc", "game.rtc", true)]
    public void Patterns_match_only_the_files_of_the_game(string filter, string relative, bool expected)
    {
        Assert.Equal(expected, SaveFilter.Parse(filter)!.Matches(relative));
    }

    [Theory]
    [InlineData("../other/*.srm")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/*")]
    [InlineData("saves/../../x")]
    [InlineData("a//b")]
    [InlineData("a|b")]
    public void Patterns_cannot_leave_the_save_folder(string filter)
    {
        Assert.NotNull(SaveFilter.Validate(filter));
        Assert.Throws<ArgumentException>(() => SaveFilter.Parse(filter));
    }

    [Fact]
    public void Empty_filter_means_the_whole_folder_and_escape_keeps_names_literal()
    {
        Assert.Null(SaveFilter.Parse("  ; "));
        Assert.Null(SaveFilter.Validate(null));
        var escaped = SaveFilter.Escape("What? *Really*");
        Assert.True(SaveFilter.Parse(escaped + ".srm")!.Matches("What? *Really*.srm"));
    }
}

public sealed class FilteredArchiveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cloudsave-filter-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string Write(string relative, string content)
    {
        var path = Path.Combine(_root, "memcards", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Restoring_a_filtered_copy_never_touches_other_games_files()
    {
        var dir = Path.Combine(_root, "memcards");
        Write("Mcd001.ps2", "tales of the abyss v1");
        Write("Mcd002.ps2", "otro juego");
        Write("Mcd003.ps2/BASLUS/save.dat", "tarjeta de carpeta");
        var filter = SaveFilter.Parse("Mcd001.ps2")!;

        var zip = Path.Combine(_root, "card.zip");
        SaveArchive.CreateZip(dir, zip, filter);
        Assert.Equal(SaveArchive.ComputeHash(dir, filter), SaveArchive.ComputeZipHash(zip));

        Write("Mcd001.ps2", "tales of the abyss v2");
        Write("Mcd002.ps2", "otro juego, cambiado");
        SaveArchive.RestoreZip(zip, dir, _root, filter);

        Assert.Equal("tales of the abyss v1", File.ReadAllText(Path.Combine(dir, "Mcd001.ps2")));
        Assert.Equal("otro juego, cambiado", File.ReadAllText(Path.Combine(dir, "Mcd002.ps2")));
        Assert.Equal("tarjeta de carpeta", File.ReadAllText(Path.Combine(dir, "Mcd003.ps2", "BASLUS", "save.dat")));
    }

    [Fact]
    public void A_copy_with_files_outside_the_filter_is_rejected_without_changing_anything()
    {
        var dir = Path.Combine(_root, "memcards");
        Write("Mcd001.ps2", "uno");
        Write("Mcd002.ps2", "dos");
        var zip = Path.Combine(_root, "all.zip");
        SaveArchive.CreateZip(dir, zip); // sin filtro: lleva las dos tarjetas

        Write("Mcd001.ps2", "uno, cambiado");
        Assert.Throws<InvalidDataException>(() => SaveArchive.RestoreZip(zip, dir, _root, SaveFilter.Parse("Mcd001.ps2")));
        Assert.Equal("uno, cambiado", File.ReadAllText(Path.Combine(dir, "Mcd001.ps2")));
        Assert.Equal("dos", File.ReadAllText(Path.Combine(dir, "Mcd002.ps2")));
    }

    [Fact]
    public void Stamp_changes_when_the_save_date_or_size_changes_but_not_for_other_games()
    {
        var dir = Path.Combine(_root, "memcards");
        var card = Write("Mcd001.ps2", "uno");
        var other = Write("Mcd002.ps2", "dos");
        var filter = SaveFilter.Parse("Mcd001.ps2");
        var before = SaveStamp.Compute(dir, filter);
        Assert.NotEqual(SaveStamp.Empty, before);
        Assert.NotNull(SaveStamp.NewestUtc(before));

        File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddHours(1));
        Assert.Equal(before, SaveStamp.Compute(dir, filter));

        File.SetLastWriteTimeUtc(card, DateTime.UtcNow.AddHours(2));
        Assert.NotEqual(before, SaveStamp.Compute(dir, filter));
        Assert.Equal(SaveStamp.Empty, SaveStamp.Compute(Path.Combine(_root, "no-existe")));
    }
}

public sealed class FilteredSyncTests : IDisposable
{
    private const string DriveFolder = "drive-folder-abyss";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cloudsave-fsync-" + Guid.NewGuid().ToString("N"));
    private readonly FakeRemote _remote;

    public FilteredSyncTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "remote"));
        _remote = new FakeRemote(Path.Combine(_root, "remote"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static Task<ConflictChoice> NoConflict(SyncConflict c) =>
        throw new Xunit.Sdk.XunitException("No se esperaba un conflicto");

    private (SaveSyncService Sync, string Saves, long GameId, string DbFile) NewPc(string name, string? filter, SyncMode mode = SyncMode.Manual)
    {
        var dir = Path.Combine(_root, name);
        var saves = Path.Combine(dir, "memcards");
        Directory.CreateDirectory(saves);
        var dbFile = Path.Combine(dir, "CloudSave.db");
        var sync = new SaveSyncService(_remote, new SyncStateStore(Path.Combine(dir, "state.json")), new SyncOptions(),
            () => new CloudSaveDbContext(dbFile), Path.Combine(dir, "work"), Path.Combine(dir, "backups"))
        {
            LockFile = Path.Combine(dir, "sync.lock"),
            LockTimeout = TimeSpan.FromMilliseconds(500),
        };
        using var db = new CloudSaveDbContext(dbFile);
        db.Database.EnsureCreated();
        var game = new Videogame
        {
            Name = "Tales of the Abyss", PathSave = saves, Created = DateTime.Now, FileFilter = filter, SyncMode = mode,
            Platform = "ps2", Folder = new DriveFolder { Name = "Tales of the Abyss", DriveId = DriveFolder, ParentId = 1 },
        };
        db.Videogames.Add(game);
        db.SaveChanges();
        return (sync, saves, game.Id, dbFile);
    }

    [Fact]
    public async Task Only_the_games_memory_card_travels_between_pcs()
    {
        var a = NewPc("a", "Mcd001.ps2");
        var b = NewPc("b", "Mcd001.ps2");
        File.WriteAllText(Path.Combine(a.Saves, "Mcd001.ps2"), "abyss, capítulo 3");
        File.WriteAllText(Path.Combine(a.Saves, "Mcd002.ps2"), "otro juego de A");
        File.WriteAllText(Path.Combine(b.Saves, "Mcd002.ps2"), "otro juego de B");

        Assert.Equal(SyncOutcome.Uploaded, (await a.Sync.SyncAsync(a.GameId, NoConflict)).Outcome);
        var backup = (await _remote.ListAsync(DriveFolder, default)).Single();
        Assert.True(backup.Partial);

        Assert.Equal(SyncOutcome.Downloaded, (await b.Sync.SyncAsync(b.GameId, NoConflict)).Outcome);
        Assert.Equal("abyss, capítulo 3", File.ReadAllText(Path.Combine(b.Saves, "Mcd001.ps2")));
        Assert.Equal("otro juego de B", File.ReadAllText(Path.Combine(b.Saves, "Mcd002.ps2")));
    }

    [Fact]
    public async Task Local_changes_are_detected_by_date_and_cleared_after_syncing()
    {
        var a = NewPc("a", "Mcd001.ps2");
        await using (var db = new CloudSaveDbContext(a.DbFile))
        {
            var card = Path.Combine(a.Saves, "Mcd001.ps2");
            File.WriteAllText(card, "v1");
            var game = await db.Videogames.AsNoTracking().SingleAsync();
            Assert.Null(a.Sync.HasLocalChanges(game)); // nunca sincronizado

            await a.Sync.SyncAsync(a.GameId, NoConflict);
            Assert.False(a.Sync.HasLocalChanges(game));

            File.WriteAllText(Path.Combine(a.Saves, "Mcd002.ps2"), "otro juego");
            Assert.False(a.Sync.HasLocalChanges(game));

            File.WriteAllText(card, "v2, más larga");
            Assert.True(a.Sync.HasLocalChanges(game));
            Assert.NotNull(a.Sync.ChangedStamp(game));

            await a.Sync.SyncAsync(a.GameId, NoConflict);
            Assert.False(a.Sync.HasLocalChanges(game));
        }
    }

    [Fact]
    public async Task A_partial_copy_is_never_restored_into_a_folder_without_filter()
    {
        var a = NewPc("a", "Mcd001.ps2");
        var b = NewPc("b", null);
        File.WriteAllText(Path.Combine(a.Saves, "Mcd001.ps2"), "abyss");
        File.WriteAllText(Path.Combine(b.Saves, "Mcd002.ps2"), "no me borres");
        await a.Sync.SyncAsync(a.GameId, NoConflict);

        await Assert.ThrowsAsync<CloudSaveException>(() => b.Sync.ForceDownloadAsync(b.GameId));
        Assert.Equal("no me borres", File.ReadAllText(Path.Combine(b.Saves, "Mcd002.ps2")));
        Assert.False(File.Exists(Path.Combine(b.Saves, "Mcd001.ps2")));
    }
}

public sealed class SchemaTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "cloudsave-schema-" + Guid.NewGuid().ToString("N") + ".db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_file); } catch { }
    }

    [Fact]
    public async Task An_old_database_gets_the_new_columns_and_keeps_its_games()
    {
        // Esquema de la base de datos original, sin las columnas nuevas
        await using (var connection = new SqliteConnection($"Data Source={_file}"))
        {
            await connection.OpenAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE "GDrive" ("id" INTEGER NOT NULL CONSTRAINT "PK_GDrive" PRIMARY KEY AUTOINCREMENT,
                    "Name" TEXT NOT NULL, "folder" TEXT NOT NULL, "ParentId" INTEGER NOT NULL);
                CREATE TABLE "Videogames" ("id" INTEGER NOT NULL CONSTRAINT "PK_Videogames" PRIMARY KEY AUTOINCREMENT,
                    "name" TEXT NOT NULL, "path" TEXT NULL, "pathSave" TEXT NULL, "created" TEXT NOT NULL,
                    "updated" TEXT NULL, "uploadDate" TEXT NULL, "upload" INTEGER NOT NULL, "folder" INTEGER NULL);
                INSERT INTO "Videogames" ("name", "pathSave", "created", "upload") VALUES ('Celeste', '~/celeste', '2024-01-01 00:00:00', 0);
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var db = new CloudSaveDbContext(_file))
        {
            await db.EnsureSchemaAsync();
            await db.EnsureSchemaAsync(); // dos veces no falla
        }
        await using (var db = new CloudSaveDbContext(_file))
        {
            var game = await db.Videogames.SingleAsync();
            Assert.Equal("Celeste", game.Name);
            Assert.Null(game.FileFilter);
            Assert.Equal(SyncMode.Automatic, game.SyncMode);

            game.FileFilter = "*.sav";
            game.SyncMode = SyncMode.Manual;
            game.Platform = "ps2";
            await db.SaveChangesAsync();
        }
        await using (var db = new CloudSaveDbContext(_file))
        {
            var game = await db.Videogames.SingleAsync();
            Assert.Equal(("*.sav", SyncMode.Manual, "ps2"), (game.FileFilter, game.SyncMode, game.Platform));
        }
    }

    [Fact]
    public void Shared_options_round_trip_through_the_drive_description()
    {
        var description = SharedSavePaths.Write(null, "~/.config/PCSX2/memcards", "linux");
        description = SharedSavePaths.WriteOptions(description, "Mcd001.ps2", "ps2", manual: true);
        Assert.Equal("~/.config/PCSX2/memcards", SharedSavePaths.Read(description, "linux"));
        Assert.Equal(("Mcd001.ps2", "ps2", true), SharedSavePaths.ReadOptions(description));

        description = SharedSavePaths.WriteOptions(description, null, null, manual: false);
        Assert.Equal((null, null, false), SharedSavePaths.ReadOptions(description));
        Assert.Equal("~/.config/PCSX2/memcards", SharedSavePaths.Read(description, "linux"));
    }
}

public sealed class EmulatorCatalogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cloudsave-emu-" + Guid.NewGuid().ToString("N"));

    public EmulatorCatalogTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void The_bundled_configuration_is_valid_and_covers_snes_to_ps4()
    {
        var defaults = EmulatorCatalog.Defaults();
        foreach (var platform in new[] { "snes", "n64", "gba", "nds", "gc", "wii", "ps1", "ps2", "ps3", "ps4", "psp", "vita", "3ds", "wiiu", "switch" })
            Assert.True(defaults.Platforms.ContainsKey(platform), platform);
        var pcsx2 = defaults.Emulators.Single(e => e.Id == "pcsx2");
        Assert.Equal("ps2", pcsx2.Platform);
        Assert.True(pcsx2.ManualByDefault);
        Assert.NotNull(pcsx2.Playtime);
        Assert.All(defaults.Emulators, e =>
        {
            Assert.NotEmpty(e.Paths.Windows);
            Assert.NotEmpty(e.Paths.Linux);
            Assert.NotEmpty(e.Paths.Macos);
            if (e.Platform != null) Assert.True(defaults.Platforms.ContainsKey(e.Platform), e.Id);
        });
    }

    [Fact]
    public void The_user_file_adds_replaces_and_disables_emulators()
    {
        var file = Path.Combine(_root, "emulators.json");
        File.WriteAllText(file, """
            {
              // comentarios y comas finales permitidos
              "version": 1,
              "emulators": [
                { "id": "retroarch", "disabled": true },
                { "id": "pcsx2", "name": "Mi PCSX2", "platform": "ps2",
                  "paths": { "windows": [], "linux": ["~/pcsx2/memcards"], "macos": [] }, "include": ["*.ps2"] },
                { "id": "snes9x", "name": "Snes9x", "platform": "snes",
                  "paths": { "windows": ["%APPDATA%/Snes9x/Saves"], "linux": [], "macos": [] }, },
              ],
              "titles": { "Mcd001": "Tales of the Abyss" },
            }
            """);
        var catalog = EmulatorCatalog.Load(file);
        Assert.Null(catalog.UserError);
        Assert.DoesNotContain(catalog.Emulators, e => e.Id == "retroarch");
        Assert.Equal("Mi PCSX2", catalog.Emulators.Single(e => e.Id == "pcsx2").Name);
        Assert.Contains(catalog.Emulators, e => e.Id == "snes9x");
        Assert.Contains(catalog.Emulators, e => e.Id == "ppsspp"); // los demás de CloudSave siguen
        Assert.Equal("Tales of the Abyss", catalog.Titles["Mcd001"]);
        Assert.Equal([8], catalog.IgdbPlatforms("ps2"));
    }

    [Fact]
    public void Use_defaults_false_keeps_only_the_users_emulators()
    {
        var file = Path.Combine(_root, "emulators.json");
        File.WriteAllText(file, """
            { "version": 1, "useDefaults": false, "emulators": [
              { "id": "mine", "name": "Mine", "paths": { "windows": [], "linux": ["/opt/mine/saves"], "macos": [] } } ] }
            """);
        var catalog = EmulatorCatalog.Load(file);
        Assert.Equal(["mine"], catalog.Emulators.Select(e => e.Id));
    }

    [Theory]
    [InlineData("""{ "version": 1, "emulators": [ { "id": "x", "name": "X", "paths": { "windows": [], "linux": ["~/../../etc"], "macos": [] } } ] }""")]
    [InlineData("""{ "version": 1, "emulators": [ { "id": "x", "name": "X", "paths": { "windows": [], "linux": ["relative/saves"], "macos": [] } } ] }""")]
    [InlineData("""{ "version": 1, "emulators": [ { "id": "x", "name": "X", "paths": { "windows": [], "linux": ["~/s"], "macos": [] }, "include": ["../*.srm"] } ] }""")]
    [InlineData("""{ "version": 1, "emulators": [ { "id": "Bad Id", "name": "X", "paths": { "windows": [], "linux": [], "macos": [] } } ] }""")]
    [InlineData("""{ "version": 1, "emulators": [ { "id": "x", "name": "X", "pahts": {} } ] }""")]
    [InlineData("""{ "version": 2 }""")]
    [InlineData("""{ "version": 1, "emulators": [ { "id": "x", "name": "X", "paths": { "windows": [], "linux": ["~/s"], "macos": [] }, "folderSubpath": "../up" } ] }""")]
    [InlineData("not json")]
    public void Invalid_user_files_are_reported_and_the_bundled_emulators_are_used(string json)
    {
        var file = Path.Combine(_root, "emulators.json");
        File.WriteAllText(file, json);
        var catalog = EmulatorCatalog.Load(file);
        Assert.NotNull(catalog.UserError);
        Assert.Contains(catalog.Emulators, e => e.Id == "pcsx2");
    }

    [Fact]
    public void The_template_is_a_valid_configuration()
    {
        var file = EmulatorCatalog.CreateUserTemplate(Path.Combine(_root, "sub", "emulators.json"));
        Assert.Null(EmulatorCatalog.Load(file).UserError);
        Assert.NotNull(EmulatorCatalog.Parse(EmulatorCatalog.DefaultsText(), "defaults"));
    }
}

public sealed class EmulatorScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cloudsave-scan-" + Guid.NewGuid().ToString("N"));

    public EmulatorScannerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string Write(string relative, string content = "x")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private EmulatorDefinition Emulator(string folder, Action<EmulatorDefinition> setup)
    {
        var path = Path.Combine(_root, folder);
        var e = new EmulatorDefinition
        {
            Id = "test", Name = "Test",
            Paths = new EmulatorPaths { Windows = [path], Linux = [path], Macos = [path] },
        };
        setup(e);
        return e;
    }

    [Fact]
    public void Pcsx2_memory_cards_are_found_as_files_and_folders()
    {
        Write("memcards/Mcd001.ps2", "tarjeta");
        Write("memcards/Mcd002.ps2/BASLUS-21386/data", "carpeta");
        Write("memcards/readme.txt");
        var e = Emulator("memcards", x => { x.Platform = "ps2"; x.Include = ["*.ps2"]; x.ManualByDefault = true; });

        var titles = new Dictionary<string, string> { ["Mcd001"] = "Tales of the Abyss" };
        var games = EmulatorScanner.ScanFolder(e, Path.Combine(_root, "memcards"), titles);

        Assert.Equal(2, games.Count);
        var abyss = games.Single(g => g.Key == "Mcd001");
        Assert.Equal("Tales of the Abyss", abyss.Name);
        Assert.Equal("Mcd001.*", abyss.FileFilter);
        Assert.True(abyss.ManualByDefault);
        Assert.Equal("ps2", abyss.Platform);
        var folderCard = games.Single(g => g.Key == "Mcd002");
        Assert.Equal("Mcd002.ps2/**", folderCard.FileFilter);
        Assert.True(SaveFilter.Parse(folderCard.FileFilter)!.Matches("Mcd002.ps2/BASLUS-21386/data"));
    }

    [Fact]
    public void Retroarch_saves_group_by_game_and_use_the_core_folder_platform()
    {
        Write("saves/Legend of Zelda, The - A Link to the Past (USA).srm");
        Write("saves/Legend of Zelda, The - A Link to the Past (USA).rtc");
        Write("saves/Snes9x/Super Metroid (Japan, USA) (En,Ja).srm");
        Write("saves/Snes9x/notes.txt");
        var e = Emulator("saves", x =>
        {
            x.Include = ["*.srm", "*.rtc"];
            x.Recursive = true;
            x.PlatformBySubfolder = new() { ["Snes9x"] = "snes" };
        });

        var games = EmulatorScanner.ScanFolder(e, Path.Combine(_root, "saves"), new Dictionary<string, string>());

        var zelda = games.Single(g => g.Name == "The Legend of Zelda - A Link to the Past");
        Assert.Equal(2, zelda.FileCount);
        Assert.Null(zelda.Platform);
        var metroid = games.Single(g => g.Name == "Super Metroid");
        Assert.Equal("snes", metroid.Platform);
        Assert.Equal("Snes9x/Super Metroid (Japan, USA) (En,Ja).*", metroid.FileFilter);
    }

    [Fact]
    public void Folder_saves_group_by_prefix_and_read_the_title_from_param_sfo()
    {
        Write("SAVEDATA/ULUS10041DATA00/DATA.BIN");
        File.WriteAllBytes(Path.Combine(_root, "SAVEDATA/ULUS10041DATA00/PARAM.SFO"), Sfo(("TITLE", "Tales of Eternia™")));
        Write("SAVEDATA/ULUS10041DATA01/DATA.BIN");
        Write("SAVEDATA/NPUH10091/DATA.BIN");
        var e = Emulator("SAVEDATA", x => { x.Platform = "psp"; x.Layout = SaveLayout.Folders; x.GroupByPrefix = 9; x.NameFrom = NameSource.Sfo; });

        var games = EmulatorScanner.ScanFolder(e, Path.Combine(_root, "SAVEDATA"), new Dictionary<string, string>());

        Assert.Equal(2, games.Count);
        var eternia = games.Single(g => g.Key == "ULUS10041");
        Assert.Equal("Tales of Eternia", eternia.Name);
        Assert.Equal(3, eternia.FileCount);
        Assert.Equal("ULUS10041*/**", eternia.FileFilter);
        Assert.Equal("NPUH10091", games.Single(g => g.Key == "NPUH10091").Name);
    }

    [Fact]
    public void Folder_subpath_keeps_installed_content_out_and_hex_ids_are_decoded()
    {
        Write("title/52534245/data/save.bin");
        Write("title/52534245/content/game.app", new string('x', 100));
        Write("title/00000002/content/only-content.app");
        var e = Emulator("title", x => { x.Layout = SaveLayout.Folders; x.FolderSubpath = "data"; x.NameFrom = NameSource.HexAscii; });

        var games = EmulatorScanner.ScanFolder(e, Path.Combine(_root, "title"), new Dictionary<string, string>());

        var wii = Assert.Single(games);
        Assert.Equal("RSBE", wii.Name);
        Assert.Equal("52534245/data/**", wii.FileFilter);
        Assert.Equal(1, wii.FileCount);
    }

    [Fact]
    public void Single_layout_is_one_entry_and_missing_folders_are_skipped()
    {
        Write("GC/USA/Card A/01-GALE.gci");
        Write("GC/EUR/MemoryCardA.EUR.raw");
        var e = Emulator("GC", x => { x.Layout = SaveLayout.Single; x.Title = "GameCube cards"; x.Platform = "gc"; });

        var games = EmulatorScanner.ScanFolder(e, Path.Combine(_root, "GC"), new Dictionary<string, string>());
        var cards = Assert.Single(games);
        Assert.Equal("GameCube cards", cards.Name);
        Assert.Null(cards.FileFilter);
        Assert.Equal(2, cards.FileCount);

        Assert.Empty(EmulatorScanner.ExistingFolders([Path.Combine(_root, "no-existe"), "%NO_EXISTE_ESTA_VARIABLE%/x", "relativa"]));
        Assert.Single(EmulatorScanner.ExistingFolders([Path.Combine(_root, "GC")]));
    }

    [Theory]
    [InlineData("Legend of Zelda, The - A Link to the Past (USA).srm", "The Legend of Zelda - A Link to the Past")]
    [InlineData("Super Mario World (USA) [!].sfc.srm", "Super Mario World")]
    [InlineData("Final_Fantasy_VI (J) (T+Eng).sav", "Final Fantasy VI")]
    [InlineData("Dr. Mario.srm", "Dr. Mario")]
    [InlineData("Mcd001.ps2", "Mcd001")]
    public void Rom_names_are_cleaned_for_display_and_covers(string file, string expected)
    {
        Assert.Equal(expected, RomName.Clean(file));
    }

    [Fact]
    public void Param_sfo_reader_survives_garbage_and_prefers_the_game_title()
    {
        Assert.Null(ParamSfo.ReadTitle(new byte[] { 0, 1, 2 }));
        Assert.Null(ParamSfo.ReadTitle(Encoding.ASCII.GetBytes("\0PSF" + new string('\xff', 40))));
        var bytes = Sfo(("SAVEDATA_TITLE", "Partida 1"), ("TITLE", "Persona 3 Portable"));
        Assert.Equal("Persona 3 Portable", ParamSfo.ReadTitle(bytes));
        // Desplazamientos fuera del archivo: sin título, sin excepción
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 0xFFFFFF);
        Assert.Null(ParamSfo.ReadTitle(bytes));
    }

    [Fact]
    public void Playtime_files_from_pcsx2_and_duckstation_are_read()
    {
        var times = PlaytimeReader.Parse("""
            SLUS-21386                       194400               1734567890
            SLUS-00067 12
            garbage
            SLUS-99999 notanumber 1
            """);
        Assert.Equal(TimeSpan.FromHours(54), times["SLUS-21386"].Total);
        Assert.Equal(new DateTime(2024, 12, 19, 0, 24, 50, DateTimeKind.Utc), times["slus-21386"].LastPlayedUtc);
        Assert.Equal(TimeSpan.FromSeconds(12), times["SLUS-00067"].Total);
        Assert.Null(times["SLUS-00067"].LastPlayedUtc);
        Assert.Equal(2, times.Count);
    }

    /// <summary>PARAM.SFO mínimo con claves de texto UTF-8.</summary>
    internal static byte[] Sfo(params (string Key, string Value)[] entries)
    {
        var keys = new MemoryStream();
        var data = new MemoryStream();
        var index = new List<(int KeyOffset, int Length, int DataOffset)>();
        foreach (var (key, value) in entries)
        {
            var keyOffset = (int)keys.Length;
            keys.Write(Encoding.ASCII.GetBytes(key + "\0"));
            var valueBytes = Encoding.UTF8.GetBytes(value + "\0");
            index.Add((keyOffset, valueBytes.Length, (int)data.Length));
            data.Write(valueBytes);
        }
        var keyTable = 20 + entries.Length * 16;
        var dataTable = keyTable + (int)keys.Length;
        var result = new byte[dataTable + data.Length];
        Encoding.ASCII.GetBytes("\0PSF").CopyTo(result, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), 0x0101);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), (uint)keyTable);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), (uint)dataTable);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), (uint)entries.Length);
        for (var i = 0; i < index.Count; i++)
        {
            var at = 20 + i * 16;
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(at), (ushort)index[i].KeyOffset);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(at + 2), 0x0204);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(at + 4), (uint)index[i].Length);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(at + 8), (uint)index[i].Length);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(at + 12), (uint)index[i].DataOffset);
        }
        keys.ToArray().CopyTo(result, keyTable);
        data.ToArray().CopyTo(result, dataTable);
        return result;
    }
}
