using System.Security.Cryptography;
using System.Text;
using CloudSave.Core.Configuration;
using IGDB;
using IGDB.Models;

namespace CloudSave.Core.Services;

/// <summary>Juego sugerido por IGDB al escribir el nombre.</summary>
/// <param name="Votes">Votos en IGDB: distingue el juego conocido de otro que se llama igual.</param>
public sealed record GameSuggestion(string Name, int? Year, string? ImageId, int Votes = 0);

/// <summary>Cuánto se tarda en terminar un juego según los jugadores de IGDB.</summary>
public sealed record TimeToBeat(TimeSpan? Hastily, TimeSpan? Normally, TimeSpan? Completely)
{
    /// <summary>La mejor estimación para «terminarlo»: la normal, o la que haya.</summary>
    public TimeSpan? Main => Normally ?? Hastily ?? Completely;
}

/// <summary>
/// Busca la portada de un juego en IGDB y la guarda en caché en disco
/// (~/.cache/CloudSave/covers) para no repetir la búsqueda en cada arranque.
/// </summary>
public sealed class CoverService
{
    // Una portada pesa unos cientos de KB: más de 10 MB no es una portada
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 10 * 1024 * 1024 };
    private readonly IgdbOptions _options;
    private IGDBClient? _client;
    private string? _clientKey; // claves con las que se creó _client

    public CoverService(IgdbOptions options)
    {
        _options = options;
    }

    public bool IsConfigured => _options.IsConfigured;

    /// <summary>
    /// Devuelve la ruta local de la portada, o null si no se encuentra el juego,
    /// no tiene portada o IGDB no está configurado. Nunca lanza por "no encontrado".
    /// </summary>
    public Task<string?> GetCoverPathAsync(string gameName, CancellationToken ct = default) =>
        GetCoverPathAsync(gameName, null, ct);

    /// <summary>
    /// Como <see cref="GetCoverPathAsync(string, CancellationToken)"/>, buscando primero entre los
    /// juegos de esas plataformas de IGDB (juegos de emulador: «Tales of the Abyss» de PS2, no el remake de 3DS).
    /// </summary>
    public async Task<string?> GetCoverPathAsync(string gameName, IReadOnlyList<int>? platforms, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gameName)) return null;

        var cacheFile = Path.Combine(AppPaths.CoverCacheDir, CacheKey(gameName) + ".jpg");
        if (File.Exists(cacheFile)) return cacheFile;
        if (!IsConfigured) return null;

        var games = await SearchGamesAsync(gameName, platforms, "id,name,cover.image_id,total_rating_count").ConfigureAwait(false);
        var imageId = PickCover(gameName, games.Select(g => ((string?)g.Name, g.Cover?.Value?.ImageId, g.TotalRatingCount ?? 0)));
        if (imageId == null) return null;
        return await SaveCoverAsync(gameName, imageId, ct).ConfigureAwait(false);
    }

    /// <summary>Busca por nombre; con plataformas, primero entre las suyas y, si no hay nada, en todas.</summary>
    private async Task<Game[]> SearchGamesAsync(string gameName, IReadOnlyList<int>? platforms, string fields)
    {
        var safe = Escape(gameName);
        var valid = platforms?.Where(p => p > 0).Distinct().Take(16).ToList() ?? [];
        if (valid.Count > 0)
        {
            var list = string.Join(',', valid);
            var onPlatform = await Client().QueryAsync<Game>(IGDBClient.Endpoints.Games,
                query: $"search \"{safe}\"; fields {fields}; where platforms = ({list}); limit 10;").ConfigureAwait(false);
            if (onPlatform is { Length: > 0 }) return onPlatform;
        }
        return await Client().QueryAsync<Game>(IGDBClient.Endpoints.Games,
            query: $"search \"{safe}\"; fields {fields}; limit 10;").ConfigureAwait(false) ?? [];
    }

    /// <summary>
    /// Cuánto se tarda en terminar el juego (datos de los jugadores de IGDB), o null si IGDB no
    /// está configurado, no encuentra el juego o no tiene datos. Nunca lanza por errores de red.
    /// </summary>
    public async Task<TimeToBeat?> GetTimeToBeatAsync(string gameName, IReadOnlyList<int>? platforms, CancellationToken ct = default)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(gameName)) return null;
        try
        {
            var games = await SearchGamesAsync(gameName, platforms, "id,name,total_rating_count").ConfigureAwait(false);
            var wanted = Normalize(gameName);
            var game = games.Where(g => Normalize(g.Name) == wanted).MaxBy(g => g.TotalRatingCount ?? 0)
                       ?? games.FirstOrDefault();
            if (game?.Id is not { } id) return null;
            ct.ThrowIfCancellationRequested();
            var times = await Client().QueryAsync<GameTimeToBeat>(IGDBClient.Endpoints.GameTimeToBeats,
                query: $"fields hastily,normally,completely; where game_id = {id};").ConfigureAwait(false);
            var t = times?.FirstOrDefault();
            if (t == null) return null;
            static TimeSpan? Span(int? seconds) => seconds is > 0 ? TimeSpan.FromSeconds(seconds.Value) : null;
            var result = new TimeToBeat(Span(t.Hastily), Span(t.Normally), Span(t.Completely));
            return result.Main == null ? null : result;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// Juegos de IGDB cuyo nombre se parece a <paramref name="text"/>, para sugerirlos al
    /// escribir. Sin claves de IGDB, o si falla la red, devuelve una lista vacía.
    /// </summary>
    public async Task<IReadOnlyList<GameSuggestion>> SearchAsync(string text, CancellationToken ct = default)
    {
        text = text.Trim();
        if (!IsConfigured || text.Length < 2) return [];
        try
        {
            // version_parent = null: sin ediciones (Deluxe, GOTY…) del mismo juego.
            // game_type: juego, expansión independiente, remake, remaster, versión ampliada y
            // port (sin DLC, paquetes ni mods).
            const string Fields = "fields name,first_release_date,cover.image_id,total_rating_count;";
            const string Filter = "version_parent = null & game_type = (0,4,8,9,10,11)";
            var safe = Escape(text);
            var games = await Client().QueryAsync<Game>(IGDBClient.Endpoints.Games,
                query: $"search \"{safe}\"; {Fields} where {Filter}; limit 8;").ConfigureAwait(false);
            // La búsqueda de IGDB no encuentra palabras a medio escribir («hollow kn»):
            // entonces se buscan los nombres que lo contienen, los más conocidos primero
            if (games is not { Length: > 0 })
                games = await Client().QueryAsync<Game>(IGDBClient.Endpoints.Games,
                    query: $"{Fields} where name ~ *\"{safe}\"* & {Filter}; sort total_rating_count desc; limit 8;")
                    .ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return RankSuggestions(text, (games ?? [])
                .Where(g => !string.IsNullOrWhiteSpace(g.Name))
                .Select(g => new GameSuggestion(g.Name.Trim(), g.FirstReleaseDate?.Year, g.Cover?.Value?.ImageId, g.TotalRatingCount ?? 0)));
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Sin red, claves no válidas, límite de peticiones…: simplemente no hay sugerencias
            return [];
        }
    }

    /// <summary>
    /// Ordena las sugerencias: primero las que se llaman exactamente como lo escrito (si hay
    /// varias, la más votada: «Hades» de 2020 antes que el de 1995), luego
    /// las que empiezan igual y después el resto, respetando el orden de IGDB dentro de cada grupo.
    /// </summary>
    public static IReadOnlyList<GameSuggestion> RankSuggestions(string text, IEnumerable<GameSuggestion> results)
    {
        var wanted = Normalize(text);
        return results
            .Select((r, i) => (r, i, n: Normalize(r.Name)))
            .OrderBy(x => x.n == wanted ? 0 : x.n.StartsWith(wanted, StringComparison.Ordinal) ? 1 : 2)
            .ThenByDescending(x => x.n == wanted ? x.r.Votes : 0)
            .ThenBy(x => x.i)
            .Select(x => x.r)
            .ToList();
    }

    /// <summary>Miniatura de la portada de una sugerencia (90×128), o null si falla.</summary>
    public static async Task<byte[]?> DownloadThumbnailAsync(string imageId, CancellationToken ct = default)
    {
        try
        {
            return await Http.GetByteArrayAsync(ImageUrl("t_cover_small", imageId), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Descarga y guarda en caché la portada elegida para un juego (la de la sugerencia que
    /// eligió el usuario), sustituyendo la que hubiera.
    /// </summary>
    public async Task<string> SaveCoverAsync(string gameName, string imageId, CancellationToken ct = default)
    {
        var cacheFile = Path.Combine(AppPaths.CoverCacheDir, CacheKey(gameName) + ".jpg");
        var bytes = await Http.GetByteArrayAsync(ImageUrl("t_cover_big", imageId), ct).ConfigureAwait(false);

        // Escritura atómica: primero a un temporal y luego se mueve
        var tmp = cacheFile + ".tmp";
        await File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
        File.Move(tmp, cacheFile, overwrite: true);
        return cacheFile;
    }

    // El identificador viene de la respuesta de IGDB: solo letras y números antes de ponerlo en la URL
    private static string ImageUrl(string size, string imageId) =>
        imageId.Length is > 0 and <= 64 && imageId.All(char.IsAsciiLetterOrDigit)
            ? $"https://images.igdb.com/igdb/image/upload/{size}/{imageId}.jpg"
            : throw new HttpRequestException("Identificador de imagen no válido.");

    // Escapamos comillas para que un nombre como 'Assassin"s' no rompa la consulta
    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private IGDBClient Client()
    {
        // Si el usuario cambia las claves en Ajustes, se crea un cliente nuevo
        var key = _options.ClientId + "\n" + _options.ClientSecret;
        if (_client == null || _clientKey != key)
        {
            _client = new IGDBClient(_options.ClientId, _options.ClientSecret);
            _clientKey = key;
        }
        return _client;
    }

    /// <summary>
    /// Elige la portada: la del juego que se llama igual (sin contar mayúsculas, acentos ni
    /// signos), y si no hay ninguno, la del primer resultado de IGDB. Así «Elden Ring» no
    /// se queda con la portada de «Elden Ring Nightreign» aunque IGDB la ponga antes. Si hay
    /// varios que se llaman igual, la del más votado.
    /// </summary>
    public static string? PickCover(string gameName, IEnumerable<(string? Name, string? ImageId, int Votes)> results)
    {
        var withCover = results.Where(r => !string.IsNullOrEmpty(r.ImageId)).ToList();
        var wanted = Normalize(gameName);
        return withCover.Where(r => Normalize(r.Name) == wanted).OrderByDescending(r => r.Votes).FirstOrDefault().ImageId
               ?? withCover.FirstOrDefault().ImageId;
    }

    private static string Normalize(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        var sb = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    public static void ClearCache()
    {
        foreach (var file in Directory.EnumerateFiles(AppPaths.CoverCacheDir))
            File.Delete(file);
    }

    private static string CacheKey(string gameName)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(gameName.Trim().ToLowerInvariant()));
        return Convert.ToHexString(hash, 0, 12).ToLowerInvariant();
    }
}
