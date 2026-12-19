using System.Net;
using System.Text.Json;
using CloudSave.Core.Configuration;
using CloudSave.Core.Services;

namespace CloudSave.Core.SaveLocations;

/// <summary>Lo que se sabe de dónde guarda un juego sus partidas.</summary>
/// <param name="ManifestName">Nombre del juego en el manifiesto.</param>
/// <param name="Guesses">Carpetas posibles en este PC, la más probable primero.</param>
/// <param name="CloudStores">Tiendas que ya guardan sus partidas en su nube (steam, gog…).</param>
public sealed record SaveLocationResult(string ManifestName, IReadOnlyList<SaveLocationGuess> Guesses,
    IReadOnlyList<string> CloudStores);

/// <summary>
/// Propone la carpeta de partidas de un juego con el manifiesto público de Ludusavi
/// (https://github.com/mtkennerly/ludusavi-manifest), hecho con los datos de PCGamingWiki.
/// Se descarga de GitHub la primera vez y se guarda un resumen en la caché, que se renueva
/// cada semana. No se envía nada del usuario: ni siquiera el nombre del juego, que se busca aquí.
/// </summary>
public sealed class SaveLocationService
{
    public static readonly Uri ManifestUri =
        new("https://raw.githubusercontent.com/mtkennerly/ludusavi-manifest/refs/heads/data/data/manifest.yaml");
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);
    private const long MaxManifestBytes = 200L * 1024 * 1024; // hoy ocupa unos 18 MB
    private const int CacheVersion = 2; // 2: rutas de macOS

    private readonly string _cacheFile;
    private readonly Func<SaveLocationEnvironment> _environment;
    private readonly HttpMessageHandler? _handler;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ManifestIndex? _index;
    private DateTime _checkedUtc;
    private HttpClient? _http;

    public SaveLocationService(string? cacheFile = null, Func<SaveLocationEnvironment>? environment = null,
        HttpMessageHandler? handler = null)
    {
        _cacheFile = cacheFile ?? Path.Combine(AppPaths.CacheDir, "save-locations.json");
        _environment = environment ?? SaveLocationEnvironment.Current;
        _handler = handler;
    }

    /// <summary>
    /// Dónde guarda el juego las partidas en este PC, o null si el manifiesto no lo tiene o no
    /// se ha podido descargar (sin conexión): proponer una carpeta nunca es imprescindible.
    /// </summary>
    public async Task<SaveLocationResult?> FindAsync(string gameName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gameName)) return null;
        var index = await GetIndexAsync(ct).ConfigureAwait(false);
        var game = index?.Find(gameName);
        if (game == null) return null;
        var guesses = await Task.Run(() => SaveLocationFinder.Find(game, _environment()), ct).ConfigureAwait(false);
        return new SaveLocationResult(game.Name, guesses, game.Cloud);
    }

    public async Task<ManifestIndex?> GetIndexAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_index == null) await LoadCacheAsync(ct).ConfigureAwait(false);
            if (_index == null || DateTime.UtcNow - _checkedUtc > MaxAge)
                await DownloadAsync(ct).ConfigureAwait(false);
            return _index;
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class CacheFile
    {
        public int Version { get; set; }
        public string? ETag { get; set; }
        public DateTime CheckedUtc { get; set; }
        public ManifestIndex Index { get; set; } = new();
    }

    private string? _etag;

    private async Task LoadCacheAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(_cacheFile)) return;
            await using var stream = File.OpenRead(_cacheFile);
            var cache = await JsonSerializer.DeserializeAsync<CacheFile>(stream, cancellationToken: ct).ConfigureAwait(false);
            if (cache?.Version != CacheVersion) return;
            _index = cache.Index;
            _etag = cache.ETag;
            _checkedUtc = cache.CheckedUtc;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Caché dañada: se descarga de nuevo
        }
    }

    private async Task DownloadAsync(CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ManifestUri);
            if (_index != null && _etag != null) request.Headers.TryAddWithoutValidation("If-None-Match", _etag);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotModified && _index != null)
            {
                _checkedUtc = DateTime.UtcNow;
                await SaveCacheAsync(ct).ConfigureAwait(false);
                return;
            }
            if (!response.IsSuccessStatusCode) return;

            await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var limited = new LimitedStream(body, MaxManifestBytes);
            using var reader = new StreamReader(limited);
            var index = await Task.Run(() => ManifestIndex.Parse(reader), ct).ConfigureAwait(false);
            if (index.Games.Count == 0) return;

            _index = index;
            _etag = response.Headers.ETag?.ToString();
            _checkedUtc = DateTime.UtcNow;
            await SaveCacheAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or YamlDotNet.Core.YamlException
                                      or InvalidOperationException or TaskCanceledException { CancellationToken.IsCancellationRequested: false })
        {
            // Sin conexión, GitHub no responde o el archivo no se entiende: se sigue con la caché (si la hay)
        }
    }

    private async Task SaveCacheAsync(CancellationToken ct)
    {
        try
        {
            var temp = _cacheFile + ".tmp";
            await using (var stream = File.Create(temp))
                await JsonSerializer.SerializeAsync(stream,
                    new CacheFile { Version = CacheVersion, ETag = _etag, CheckedUtc = _checkedUtc, Index = _index! },
                    cancellationToken: ct).ConfigureAwait(false);
            File.Move(temp, _cacheFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Sin caché: se volverá a descargar la próxima vez que se abra CloudSave
        }
    }

    private HttpClient Http => _http ??= CreateClient();

    private HttpClient CreateClient()
    {
        var handler = _handler ?? new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(90) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"CloudSave/{UpdateService.CurrentVersion}");
        return client;
    }

    /// <summary>Corta la lectura si el archivo es mucho más grande de lo esperado.</summary>
    private sealed class LimitedStream(Stream inner, long max) : Stream
    {
        private long _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            Count(await inner.ReadAsync(buffer, ct).ConfigureAwait(false));

        private int Count(int n)
        {
            _read += n;
            if (_read > max) throw new IOException("El manifiesto de carpetas de partidas es demasiado grande.");
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
