using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CloudSave.Core.Configuration;
using CloudSave.Core.Localization;
using CloudSave.Core.Services;

namespace CloudSave.Core.Backlog;

/// <summary>Usuario y clave de la API web de RetroAchievements (retroachievements.org/settings).</summary>
public sealed record RetroAchievementsAccount(string User, string ApiKey);

/// <summary>Tu progreso en los logros de un juego.</summary>
/// <param name="HighestAward">«beaten-softcore», «beaten-hardcore», «completed», «mastered» o null.</param>
public sealed record AchievementProgress(
    string Title,
    string? Console,
    int Earned,
    int Total,
    int PointsEarned,
    int PointsTotal,
    string? HighestAward,
    IReadOnlyList<Achievement> Achievements)
{
    /// <summary>RetroAchievements cuenta el juego como terminado (o completado, o dominado).</summary>
    public bool IsBeaten => HighestAward is { } a &&
        (a.StartsWith("beaten", StringComparison.OrdinalIgnoreCase) || a is "completed" or "mastered");
}

public sealed record Achievement(int Id, string Title, string Description, int Points, DateTime? EarnedUtc);

/// <summary>Un juego de RetroAchievements (para buscar su número).</summary>
public sealed record RetroGame(int Id, string Title, string? Console, int Achievements);

/// <summary>
/// Trofeos de RetroAchievements (los que usa PCSX2 para PS2, DuckStation, PPSSPP, RetroArch…).
/// Solo habla con https://retroachievements.org, con tu usuario y tu clave de la API web, que
/// se guardan en tu PC con permisos solo para ti (retroachievements.json). Nunca se escriben en
/// mensajes de error ni en el registro.
/// </summary>
public sealed class RetroAchievementsClient
{
    private const string BaseUrl = "https://retroachievements.org/API/";
    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(20),
        MaxResponseContentBufferSize = 16 * 1024 * 1024,
    };
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        // Algunas respuestas traen los números entre comillas ("ID": "1234")
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private readonly string _accountFile;
    private readonly HttpClient _http;
    private readonly string _cacheDir;

    public RetroAchievementsClient(string? accountFile = null, HttpClient? http = null, string? cacheDir = null)
    {
        _accountFile = accountFile ?? Path.Combine(AppPaths.ConfigDir, "retroachievements.json");
        _http = http ?? SharedHttp;
        _cacheDir = cacheDir ?? AppPaths.CacheDir;
    }

    // ---------------------------------------------------------------- Cuenta

    public RetroAchievementsAccount? Account
    {
        get
        {
            try
            {
                if (!File.Exists(_accountFile)) return null;
                Private.RestrictFile(_accountFile);
                var account = JsonSerializer.Deserialize<RetroAchievementsAccount>(File.ReadAllText(_accountFile), Json);
                return account is { User.Length: > 0, ApiKey.Length: > 0 } ? account : null;
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public bool IsConfigured => Account != null;

    /// <summary>Guarda (o con null, borra) la cuenta. Comprueba el formato, no que sea correcta.</summary>
    public void SaveAccount(RetroAchievementsAccount? account)
    {
        if (account == null)
        {
            if (File.Exists(_accountFile)) File.Delete(_accountFile);
            return;
        }
        var user = account.User.Trim();
        var key = account.ApiKey.Trim();
        if (user.Length is 0 or > 32 || !user.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
            throw new CloudSaveException(L.T("El usuario de RetroAchievements no es válido."));
        if (key.Length is < 16 or > 64 || !key.All(char.IsAsciiLetterOrDigit))
            throw new CloudSaveException(L.T("La clave de la API web de RetroAchievements no es válida (la tienes en retroachievements.org → Ajustes → Keys)."));
        Directory.CreateDirectory(Path.GetDirectoryName(_accountFile)!);
        Private.WriteAllText(_accountFile, JsonSerializer.Serialize(new RetroAchievementsAccount(user, key)));
    }

    // ---------------------------------------------------------------- Consultas

    /// <summary>Tu progreso en un juego. Lanza CloudSaveException con un mensaje para el usuario.</summary>
    public async Task<AchievementProgress> GetProgressAsync(int gameId, CancellationToken ct = default)
    {
        var account = Account ?? throw new CloudSaveException(L.T("Pon tu usuario y tu clave de RetroAchievements en Ajustes."));
        var json = await GetAsync(account, "API_GetGameInfoAndUserProgress.php",
            $"g={gameId}&u={Uri.EscapeDataString(account.User)}&a=1", ct).ConfigureAwait(false);
        return ParseProgress(json);
    }

    /// <summary>Juegos con logros de una consola cuyo nombre se parece a <paramref name="text"/>.</summary>
    public async Task<IReadOnlyList<RetroGame>> SearchAsync(int consoleId, string text, CancellationToken ct = default)
    {
        var account = Account ?? throw new CloudSaveException(L.T("Pon tu usuario y tu clave de RetroAchievements en Ajustes."));
        if (consoleId is <= 0 or > 1000) return [];
        var games = await GetGameListAsync(account, consoleId, ct).ConfigureAwait(false);
        var wanted = Normalize(text);
        if (wanted.Length == 0) return [];
        return games
            .Select(g => (g, n: Normalize(g.Title)))
            .Where(x => x.n.Contains(wanted, StringComparison.Ordinal))
            .OrderBy(x => x.n == wanted ? 0 : x.n.StartsWith(wanted, StringComparison.Ordinal) ? 1 : 2)
            .ThenBy(x => x.g.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(20)
            .Select(x => x.g)
            .ToList();
    }

    /// <summary>La lista de juegos de una consola, guardada un día en la caché (es grande).</summary>
    private async Task<IReadOnlyList<RetroGame>> GetGameListAsync(RetroAchievementsAccount account, int consoleId, CancellationToken ct)
    {
        var cache = Path.Combine(_cacheDir, $"ra-games-{consoleId}.json");
        string json;
        if (File.Exists(cache) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cache) < TimeSpan.FromDays(1))
        {
            json = await File.ReadAllTextAsync(cache, ct).ConfigureAwait(false);
        }
        else
        {
            json = await GetAsync(account, "API_GetGameList.php", $"i={consoleId}&f=1", ct).ConfigureAwait(false);
            Directory.CreateDirectory(_cacheDir);
            await File.WriteAllTextAsync(cache, json, ct).ConfigureAwait(false);
        }
        return ParseGameList(json);
    }

    private async Task<string> GetAsync(RetroAchievementsAccount account, string endpoint, string query, CancellationToken ct)
    {
        // La clave va en la dirección porque así lo pide la API de RetroAchievements (siempre por HTTPS)
        var url = $"{BaseUrl}{endpoint}?{query}&y={Uri.EscapeDataString(account.ApiKey)}";
        HttpResponseMessage response;
        try
        {
            response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            // El mensaje de la excepción podría llevar la dirección (con la clave): no se muestra
            throw new CloudSaveException(L.T("No se ha podido conectar con RetroAchievements. Revisa la conexión."));
        }
        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new CloudSaveException(L.T("RetroAchievements no acepta tu usuario o tu clave. Revísalos en Ajustes."));
            if (!response.IsSuccessStatusCode)
                throw new CloudSaveException(L.T($"RetroAchievements ha respondido con un error ({(int)response.StatusCode})."));
            return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
    }

    // ---------------------------------------------------------------- Respuestas

    public static AchievementProgress ParseProgress(string json)
    {
        GameProgressDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<GameProgressDto>(json, Json);
        }
        catch (JsonException)
        {
            throw new CloudSaveException(L.T("RetroAchievements ha devuelto una respuesta que no se entiende."));
        }
        if (dto?.Title == null)
            throw new CloudSaveException(L.T("RetroAchievements no conoce ese juego. Revisa su número."));

        // Sin logros, la API devuelve [] en vez de {}
        var raw = new List<AchievementDto>();
        if (dto.Achievements.ValueKind == JsonValueKind.Object)
            foreach (var p in dto.Achievements.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Object && p.Value.Deserialize<AchievementDto>(Json) is { } a)
                    raw.Add(a);
        var achievements = raw
            .Select(a => new Achievement(a.Id, a.Title ?? "", a.Description ?? "", a.Points,
                ParseDate(a.DateEarnedHardcore) ?? ParseDate(a.DateEarned)))
            .OrderBy(a => a.EarnedUtc == null).ThenBy(a => a.EarnedUtc).ThenBy(a => a.Id)
            .ToList();
        var earned = achievements.Count(a => a.EarnedUtc != null);
        return new AchievementProgress(dto.Title, dto.ConsoleName,
            Math.Max(earned, dto.NumAwardedToUser), Math.Max(achievements.Count, dto.NumAchievements),
            achievements.Where(a => a.EarnedUtc != null).Sum(a => a.Points), achievements.Sum(a => a.Points),
            string.IsNullOrWhiteSpace(dto.HighestAwardKind) ? null : dto.HighestAwardKind, achievements);
    }

    public static IReadOnlyList<RetroGame> ParseGameList(string json)
    {
        try
        {
            var list = JsonSerializer.Deserialize<List<GameListDto>>(json, Json) ?? new();
            return list.Where(g => g.Id > 0 && !string.IsNullOrWhiteSpace(g.Title))
                .Select(g => new RetroGame(g.Id, g.Title!.Trim(), g.ConsoleName, g.NumAchievements)).ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static DateTime? ParseDate(string? text) =>
        DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var d)
            ? d : null;

    private static string Normalize(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        var sb = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD))
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    private sealed class GameProgressDto
    {
        public string? Title { get; set; }
        public string? ConsoleName { get; set; }
        public int NumAchievements { get; set; }
        public int NumAwardedToUser { get; set; }
        public string? HighestAwardKind { get; set; }
        public JsonElement Achievements { get; set; }
    }

    private sealed class AchievementDto
    {
        [JsonPropertyName("ID")] public int Id { get; set; }
        public string? Title { get; set; }
        public string? Description { get; set; }
        public int Points { get; set; }
        public string? DateEarned { get; set; }
        public string? DateEarnedHardcore { get; set; }
    }

    private sealed class GameListDto
    {
        [JsonPropertyName("ID")] public int Id { get; set; }
        public string? Title { get; set; }
        public string? ConsoleName { get; set; }
        public int NumAchievements { get; set; }
    }
}
