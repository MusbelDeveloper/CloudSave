using System.Net;
using CloudSave.Core.SaveLocations;

namespace CloudSave.Core.Tests;

public sealed class SaveLocationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cloudsave-locations-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private const string Manifest = """
        Hollow Knight:
          cloud:
            gog: true
            steam: true
          files:
            "<base>/hollow_knight_Data/Config.ini":
              tags:
                - config
            "<home>/AppData/LocalLow/Team Cherry/Hollow Knight/*.dat":
              tags:
                - save
              when:
                - os: windows
            "<home>/Library/Application Support/unity.Team Cherry.Hollow Knight":
              tags:
                - save
              when:
                - os: mac
            "<xdgConfig>/unity3d/Team Cherry/Hollow Knight/*.dat":
              tags:
                - save
              when:
                - os: linux
          steam:
            id: 367520
        Elden Ring:
          files:
            "<winAppData>/EldenRing/<storeUserId>":
              tags:
                - save
              when:
                - os: windows
          steam:
            id: 1245620
        "Baldur's Gate 3":
          files:
            "<xdgData>/Larian Studios/Baldur's Gate 3/PlayerProfiles":
              when:
                - os: linux
        Otro nombre:
          alias: Hollow Knight
        Solo config:
          files:
            "<xdgConfig>/SoloConfig":
              tags:
                - config
        """;

    private static ManifestIndex Index() => ManifestIndex.Parse(new StringReader(Manifest));

    [Fact]
    public void Reads_save_paths_steam_id_cloud_and_aliases()
    {
        var index = Index();
        var hk = index.Find("hollow knight")!;
        Assert.Equal(367520, hk.SteamId);
        Assert.Equal(["gog", "steam"], hk.Cloud);
        // Sin la de configuración; cada una vale solo en su sistema
        Assert.Equal(3, hk.Files.Count);
        Assert.Contains(hk.Files, f => f.Path.StartsWith("<home>/AppData") && f.Windows && !f.Linux && !f.Mac);
        Assert.Contains(hk.Files, f => f.Path.StartsWith("<xdgConfig>") && f.Linux && !f.Windows && !f.Mac);
        Assert.Contains(hk.Files, f => f.Path.Contains("Library") && f.Mac && !f.Linux && !f.Windows);

        Assert.Same(hk, index.Find("Otro nombre"));
        Assert.NotNull(index.Find("BALDURS GATE 3")); // sin signos ni mayúsculas
        Assert.Null(index.Find("Solo config")); // sin partidas no interesa
        Assert.Null(index.Find(""));
    }

    [Fact]
    public void Resolve_cuts_at_wildcards_and_unknown_placeholders()
    {
        var folders = new Dictionary<string, string> { ["<home>"] = "/h", ["<winAppData>"] = "/h/AppData/Roaming" };
        Assert.Equal(Path.Combine("/h/AppData/Roaming", "EldenRing"),
            SaveLocationFinder.Resolve("<winAppData>/EldenRing/<storeUserId>", folders, "yo"));
        Assert.Equal(Path.Combine("/h", "AppData", "LocalLow", "Team Cherry", "Hollow Knight"),
            SaveLocationFinder.Resolve("<home>/AppData/LocalLow/Team Cherry/Hollow Knight/*.dat", folders, "yo"));
        Assert.Equal(Path.Combine("/h", "Juego", "yo"), SaveLocationFinder.Resolve("<home>/Juego/<osUserName>/x*", folders, "yo"));
        // Un archivo concreto que no existe: su carpeta
        Assert.Equal(Path.Combine("/h", "Juego"), SaveLocationFinder.Resolve("<home>/Juego/save.dat", folders, "yo"));

        Assert.Null(SaveLocationFinder.Resolve("<winAppData>/*.sav", folders, "yo")); // sería AppData entera
        Assert.Null(SaveLocationFinder.Resolve("<base>/Saves", folders, "yo")); // carpeta de instalación: desconocida
        Assert.Null(SaveLocationFinder.Resolve("<home>/../etc", folders, "yo"));
    }

    [SkippableUnixFact]
    public void Finds_native_linux_folders_and_proton_prefixes_preferring_the_used_one()
    {
        var home = Path.Combine(_root, "home");
        var library = Path.Combine(_root, "SteamLibrary");
        var env = new SaveLocationEnvironment
        {
            Home = home,
            UserName = "yo",
            Folders = new() { ["<home>"] = home, ["<xdgConfig>"] = Path.Combine(home, ".config"), ["<xdgData>"] = Path.Combine(home, ".local/share") },
            SteamLibraries = [library],
        };
        var index = Index();

        // Nada en disco: la ruta nativa de Linux, aún sin existir; Proton no (no hay prefijo)
        var guesses = SaveLocationFinder.Find(index.Find("Hollow Knight")!, env);
        var native = Path.Combine(home, ".config", "unity3d", "Team Cherry", "Hollow Knight");
        Assert.Equal([new SaveLocationGuess(native, false, false)], guesses);

        // El juego se ha usado con Proton y ha guardado: esa va primero
        var proton = Path.Combine(library, "steamapps", "compatdata", "367520", "pfx", "drive_c", "users", "steamuser",
            "AppData", "LocalLow", "Team Cherry", "Hollow Knight");
        Directory.CreateDirectory(proton);
        File.WriteAllText(Path.Combine(proton, "user1.dat"), "partida");
        guesses = SaveLocationFinder.Find(index.Find("Hollow Knight")!, env);
        Assert.Equal(new SaveLocationGuess(proton, true, true), guesses[0]);
        Assert.Contains(new SaveLocationGuess(native, false, false), guesses);

        // Juego solo de Windows sin prefijo de Proton: nada que proponer
        Assert.Empty(SaveLocationFinder.Find(index.Find("Elden Ring")!, env));
    }

    [SkippableUnixFact]
    public void On_macos_uses_the_mac_paths_and_never_proton()
    {
        var home = Path.Combine(_root, "home");
        var library = Path.Combine(_root, "SteamLibrary");
        var env = new SaveLocationEnvironment
        {
            IsMac = true,
            Home = home,
            UserName = "yo",
            Folders = new()
            {
                ["<home>"] = home,
                ["<xdgConfig>"] = Path.Combine(home, "Library", "Preferences"),
                ["<xdgData>"] = Path.Combine(home, "Library", "Application Support"),
            },
            SteamLibraries = [library],
        };
        // Aunque exista un prefijo de Proton, en macOS no se usa
        Directory.CreateDirectory(Path.Combine(library, "steamapps", "compatdata", "367520", "pfx", "drive_c"));
        var index = Index();

        var guesses = SaveLocationFinder.Find(index.Find("Hollow Knight")!, env);
        var mac = Path.Combine(home, "Library", "Application Support", "unity.Team Cherry.Hollow Knight");
        Assert.Equal([new SaveLocationGuess(mac, false, false)], guesses);

        // Las rutas de Linux no valen en macOS, ni las de Windows
        Assert.Empty(SaveLocationFinder.Find(index.Find("Baldur's Gate 3")!, env));
        Assert.Empty(SaveLocationFinder.Find(index.Find("Elden Ring")!, env));
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        public int Requests;
        public bool Offline;
        public string? LastIfNoneMatch;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            if (Offline) throw new HttpRequestException("sin conexión");
            LastIfNoneMatch = request.Headers.TryGetValues("If-None-Match", out var v) ? v.Single() : null;
            if (LastIfNoneMatch == "\"v1\"")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Manifest) };
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v1\"");
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task Downloads_once_then_uses_the_cache_and_works_offline()
    {
        var cache = Path.Combine(_root, "cache", "save-locations.json");
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        var env = () => new SaveLocationEnvironment { Folders = new() { ["<xdgConfig>"] = "/c" } };
        var server = new FakeServer();

        var first = await new SaveLocationService(cache, env, server).FindAsync("Hollow Knight");
        Assert.Equal("Hollow Knight", first!.ManifestName);
        Assert.Equal(1, server.Requests);
        Assert.True(File.Exists(cache));

        // Otro arranque con la caché reciente: no se descarga nada
        server.Offline = true;
        var again = await new SaveLocationService(cache, env, server).FindAsync("Hollow Knight");
        Assert.NotNull(again);
        Assert.Equal(1, server.Requests);

        // Desconocido o sin conexión y sin caché: null, sin errores
        Assert.Null(await new SaveLocationService(cache, env, server).FindAsync("No existe"));
        Assert.Null(await new SaveLocationService(Path.Combine(_root, "otra.json"), env, server).FindAsync("Hollow Knight"));
    }

    [Fact]
    public async Task An_old_cache_is_checked_with_its_etag()
    {
        var cache = Path.Combine(_root, "cache", "save-locations.json");
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        var env = () => new SaveLocationEnvironment();
        var server = new FakeServer();
        await new SaveLocationService(cache, env, server).GetIndexAsync();

        // La caché tiene más de una semana
        var json = File.ReadAllText(cache);
        var old = System.Text.RegularExpressions.Regex.Replace(json, "\"CheckedUtc\":\"[^\"]+\"", "\"CheckedUtc\":\"2020-01-01T00:00:00Z\"");
        File.WriteAllText(cache, old);

        var index = await new SaveLocationService(cache, env, server).GetIndexAsync();
        Assert.Equal(2, server.Requests);
        Assert.Equal("\"v1\"", server.LastIfNoneMatch); // 304: se sigue usando la caché
        Assert.NotNull(index!.Find("Hollow Knight"));
        Assert.DoesNotContain("2020-01-01", File.ReadAllText(cache));
    }
}
