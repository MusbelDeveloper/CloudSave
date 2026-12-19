using System.Text.Json;
using System.Text.Json.Serialization;
using CloudSave.Core.Configuration;
using CloudSave.Core.Localization;
using CloudSave.Core.Services;

namespace CloudSave.Core.Backlog;

/// <summary>Un juego del backlog.</summary>
public sealed class BacklogItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>Plataforma (id de emulators.json, p. ej. "ps2"), o null para PC.</summary>
    public string? Platform { get; set; }
    /// <summary>Serie del juego en el emulador (SLUS-21386), para leer las horas de playtime.dat.</summary>
    public string? Serial { get; set; }
    /// <summary>Juego en RetroAchievements (el número de su página), para los trofeos.</summary>
    public int? RetroAchievementsId { get; set; }
    /// <summary>Horas para terminarlo que ha puesto el usuario (mandan sobre las de IGDB).</summary>
    public double? TargetHours { get; set; }
    /// <summary>Horas para terminarlo según IGDB (se guardan para no preguntar cada vez).</summary>
    public double? IgdbHours { get; set; }
    /// <summary>Tiempo contado con el cronómetro de CloudSave (además del del emulador).</summary>
    public double TimerSeconds { get; set; }
    /// <summary>Cronómetro en marcha desde esta hora (sobrevive a cerrar CloudSave).</summary>
    public DateTime? SessionStartedUtc { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? StartedUtc { get; set; }
    public DateTime? BeatenUtc { get; set; }
    /// <summary>Último progreso de RetroAchievements que se ha visto.</summary>
    public int AchievementsEarned { get; set; }
    public int AchievementsTotal { get; set; }
    public int PointsEarned { get; set; }
    public int PointsTotal { get; set; }

    [JsonIgnore] public bool IsBeaten => BeatenUtc != null;
    [JsonIgnore] public double? GoalHours => TargetHours ?? IgdbHours;
}

public sealed class BacklogFile
{
    public int Version { get; set; } = 1;
    /// <summary>En orden: el primero sin terminar es el juego principal.</summary>
    public List<BacklogItem> Items { get; set; } = new();
}

/// <summary>Nivel del jugador según lo que ha terminado.</summary>
public sealed record BacklogLevel(int Level, int Xp, int XpForThisLevel, int XpForNextLevel)
{
    public double Progress => XpForNextLevel == XpForThisLevel ? 0
        : (double)(Xp - XpForThisLevel) / (XpForNextLevel - XpForThisLevel);
}

/// <summary>
/// Backlog con candado: solo se puede jugar al juego principal (el primero sin terminar).
/// Los demás están bloqueados hasta que lo termines; entonces se desbloquea el siguiente.
/// Se guarda en backlog.json (carpeta de configuración, o la de las opciones para tenerlo
/// en un repositorio propio). Toda la lógica está aquí, sin interfaz, para poder probarla.
/// </summary>
public sealed class BacklogService
{
    public const int MaxItems = 1000;
    public const long MaxFileBytes = 4 * 1024 * 1024;
    public const int XpPerBeatenGame = 1000;
    public const int XpPerHour = 10;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 16,
    };

    private readonly object _lock = new();
    private BacklogFile _data;

    public BacklogService(string file, Func<DateTime>? clock = null)
    {
        FilePath = file;
        _clock = clock ?? (() => DateTime.UtcNow);
        _data = Load(file);
    }

    private readonly Func<DateTime> _clock;

    /// <summary>Dónde se guarda.</summary>
    public string FilePath { get; }

    public static string DefaultFile(BacklogOptions? options = null) =>
        string.IsNullOrWhiteSpace(options?.File)
            ? Path.Combine(AppPaths.ConfigDir, "backlog.json")
            : Path.GetFullPath(Sync.SaveSyncService.ExpandPath(options.File));

    public IReadOnlyList<BacklogItem> Items
    {
        get { lock (_lock) return _data.Items.ToList(); }
    }

    /// <summary>El juego principal: el primero sin terminar (null si no queda ninguno).</summary>
    public BacklogItem? Active
    {
        get { lock (_lock) return _data.Items.FirstOrDefault(i => !i.IsBeaten); }
    }

    public IReadOnlyList<BacklogItem> Queue
    {
        get { lock (_lock) return _data.Items.Where(i => !i.IsBeaten).Skip(1).ToList(); }
    }

    public IReadOnlyList<BacklogItem> Beaten
    {
        get { lock (_lock) return _data.Items.Where(i => i.IsBeaten).OrderByDescending(i => i.BeatenUtc).ToList(); }
    }

    public bool IsLocked(BacklogItem item) => !item.IsBeaten && Active?.Id != item.Id;

    // ---------------------------------------------------------------- Cambios

    public BacklogItem Add(BacklogItem item)
    {
        Check(item);
        lock (_lock)
        {
            if (_data.Items.Count >= MaxItems)
                throw new CloudSaveException(L.T($"El backlog ya tiene {MaxItems} juegos."));
            if (_data.Items.Any(i => i.Id == item.Id)) item.Id = Guid.NewGuid().ToString("N");
            item.BeatenUtc = null;
            item.SessionStartedUtc = null;
            _data.Items.Add(item);
            Save();
            return item;
        }
    }

    /// <summary>Cambia los datos de un juego (nombre, plataforma, serie, objetivo…), no su estado.</summary>
    public void Update(BacklogItem changed)
    {
        Check(changed);
        lock (_lock)
        {
            var item = Find(changed.Id);
            item.Name = changed.Name.Trim();
            item.Platform = changed.Platform;
            item.Serial = changed.Serial;
            item.RetroAchievementsId = changed.RetroAchievementsId;
            item.TargetHours = changed.TargetHours;
            item.IgdbHours = changed.IgdbHours;
            Save();
        }
    }

    /// <summary>
    /// Mueve un juego de la cola. El principal no se mueve ni se puede adelantar: hay que terminarlo.
    /// </summary>
    public void Move(string id, int delta)
    {
        lock (_lock)
        {
            var item = Find(id);
            if (item.IsBeaten || Active?.Id == id)
                throw new CloudSaveException(L.T("El juego principal no se puede mover: termínalo primero."));
            var queue = _data.Items.Where(i => !i.IsBeaten).Skip(1).ToList();
            var index = queue.IndexOf(item);
            var target = Math.Clamp(index + delta, 0, queue.Count - 1);
            if (target == index) return;
            queue.RemoveAt(index);
            queue.Insert(target, item);
            var active = _data.Items.First(i => !i.IsBeaten);
            _data.Items = _data.Items.Where(i => i.IsBeaten).Append(active).Concat(queue).ToList();
            Save();
        }
    }

    /// <summary>
    /// Se puede quitar un juego bloqueado o terminado. El principal solo si aún no lo has
    /// empezado (sin horas): no vale abandonarlo a medias para pasar al siguiente.
    /// </summary>
    public bool CanRemove(BacklogItem item, TimeSpan played) =>
        item.IsBeaten || IsLocked(item) || (played == TimeSpan.Zero && item.SessionStartedUtc == null);

    public void Remove(string id, TimeSpan played)
    {
        lock (_lock)
        {
            var item = Find(id);
            if (!CanRemove(item, played))
                throw new CloudSaveException(L.T("Ya has empezado tu juego principal: termínalo para desbloquear el siguiente."));
            _data.Items.Remove(item);
            Save();
        }
    }

    public void StartTimer(string id)
    {
        lock (_lock)
        {
            var item = Find(id);
            if (IsLocked(item))
                throw new CloudSaveException(L.T($"«{item.Name}» está bloqueado: primero termina tu juego principal."));
            if (item.IsBeaten || item.SessionStartedUtc != null) return;
            var now = _clock();
            item.SessionStartedUtc = now;
            item.StartedUtc ??= now;
            Save();
        }
    }

    public void StopTimer(string id)
    {
        lock (_lock)
        {
            var item = Find(id);
            if (item.SessionStartedUtc is not { } started) return;
            // Una sesión de más de un día seguramente es un cronómetro olvidado: se limita
            var seconds = Math.Clamp((_clock() - started).TotalSeconds, 0, TimeSpan.FromHours(24).TotalSeconds);
            item.TimerSeconds += seconds;
            item.SessionStartedUtc = null;
            Save();
        }
    }

    /// <summary>Marca el juego principal como terminado y desbloquea el siguiente. Devuelve el nuevo principal.</summary>
    public BacklogItem? MarkBeaten(string id)
    {
        lock (_lock)
        {
            var item = Find(id);
            if (item.IsBeaten) return Active;
            if (IsLocked(item))
                throw new CloudSaveException(L.T($"«{item.Name}» está bloqueado: primero termina tu juego principal."));
            if (item.SessionStartedUtc != null) StopTimer(id);
            item.BeatenUtc = _clock();
            item.StartedUtc ??= item.BeatenUtc;
            Save();
            return _data.Items.FirstOrDefault(i => !i.IsBeaten);
        }
    }

    /// <summary>Guarda el último progreso de trofeos visto en RetroAchievements.</summary>
    public void SetAchievements(string id, int earned, int total, int pointsEarned, int pointsTotal)
    {
        lock (_lock)
        {
            var item = Find(id);
            item.AchievementsEarned = Math.Clamp(earned, 0, 100_000);
            item.AchievementsTotal = Math.Clamp(total, 0, 100_000);
            item.PointsEarned = Math.Clamp(pointsEarned, 0, 10_000_000);
            item.PointsTotal = Math.Clamp(pointsTotal, 0, 10_000_000);
            Save();
        }
    }

    public void SetIgdbHours(string id, double? hours)
    {
        lock (_lock)
        {
            Find(id).IgdbHours = hours is > 0 and < 100_000 ? Math.Round(hours.Value, 1) : null;
            Save();
        }
    }

    // ---------------------------------------------------------------- Cálculos

    /// <summary>
    /// Tiempo jugado: el que apunta el emulador (playtime.dat, por la serie) más el del
    /// cronómetro de CloudSave, incluida la sesión en marcha.
    /// </summary>
    public TimeSpan Played(BacklogItem item, IReadOnlyDictionary<string, Emulators.Playtime>? emulatorTimes)
    {
        var total = TimeSpan.FromSeconds(item.TimerSeconds);
        if (item.SessionStartedUtc is { } started)
            total += TimeSpan.FromSeconds(Math.Clamp((_clock() - started).TotalSeconds, 0, TimeSpan.FromHours(24).TotalSeconds));
        if (item.Serial != null && emulatorTimes != null && emulatorTimes.TryGetValue(item.Serial, out var t))
            total += t.Total;
        return total;
    }

    /// <summary>Lo que falta para la duración estimada (null si no se sabe; cero si ya la has pasado).</summary>
    public static TimeSpan? Remaining(BacklogItem item, TimeSpan played) =>
        item.GoalHours is { } goal ? TimeSpan.FromHours(Math.Max(0, goal - played.TotalHours)) : null;

    public BacklogLevel Level(IReadOnlyDictionary<string, Emulators.Playtime>? emulatorTimes)
    {
        var beaten = Beaten;
        var xp = beaten.Count * XpPerBeatenGame
                 + (int)beaten.Sum(i => Played(i, emulatorTimes).TotalHours * XpPerHour)
                 + Items.Sum(i => i.PointsEarned);
        return LevelFor(xp);
    }

    /// <summary>Nivel n necesita 500·n·(n−1) XP: 0, 1000, 3000, 6000… (cada nivel cuesta un poco más).</summary>
    public static BacklogLevel LevelFor(int xp)
    {
        xp = Math.Max(0, xp);
        var level = 1;
        while (level < 999 && XpFor(level + 1) <= xp) level++;
        return new BacklogLevel(level, xp, XpFor(level), XpFor(level + 1));
    }

    private static int XpFor(int level) => 500 * level * (level - 1);

    // ---------------------------------------------------------------- Archivo

    private BacklogItem Find(string id) =>
        _data.Items.FirstOrDefault(i => i.Id == id) ?? throw new CloudSaveException(L.T("Ese juego ya no está en el backlog."));

    private static void Check(BacklogItem item)
    {
        item.Name = item.Name?.Trim() ?? "";
        if (item.Name.Length is 0 or > 200 || item.Name.Any(char.IsControl))
            throw new CloudSaveException(L.T("Falta el nombre del juego (máximo 200 caracteres)."));
        if (item.Serial is { } s && (s.Length > 64 || s.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))))
            throw new CloudSaveException(L.T("La serie del juego no es válida (sin espacios, máximo 64 caracteres)."));
        if (item.Serial is { Length: 0 }) item.Serial = null;
        if (item.RetroAchievementsId is <= 0 or > 10_000_000)
            throw new CloudSaveException(L.T("El número del juego en RetroAchievements no es válido."));
        if (item.TargetHours is <= 0 or >= 100_000)
            throw new CloudSaveException(L.T("Las horas para terminarlo tienen que ser un número positivo."));
        if (item.Platform is { Length: > 40 }) item.Platform = null;
    }

    private static BacklogFile Load(string file)
    {
        if (!File.Exists(file)) return new BacklogFile();
        try
        {
            if (new FileInfo(file).Length > MaxFileBytes)
                throw new CloudSaveException(L.T($"{file} es demasiado grande."));
            var data = JsonSerializer.Deserialize<BacklogFile>(File.ReadAllText(file), Json) ?? new BacklogFile();
            if (data.Version != 1) throw new CloudSaveException(L.T($"{file}: versión {data.Version} no admitida."));
            data.Items = data.Items.Where(i => i != null && !string.IsNullOrWhiteSpace(i.Name)).Take(MaxItems).ToList();
            foreach (var i in data.Items)
            {
                if (string.IsNullOrWhiteSpace(i.Id) || i.Id.Length > 64) i.Id = Guid.NewGuid().ToString("N");
                if (!double.IsFinite(i.TimerSeconds) || i.TimerSeconds < 0) i.TimerSeconds = 0;
            }
            // Ids repetidos (archivo editado a mano): cada juego necesita el suyo
            foreach (var dup in data.Items.GroupBy(i => i.Id).Where(g => g.Count() > 1).SelectMany(g => g.Skip(1)))
                dup.Id = Guid.NewGuid().ToString("N");
            return data;
        }
        catch (JsonException e)
        {
            throw new CloudSaveException(L.T($"{file} no es un JSON válido: {e.Message}"));
        }
        catch (IOException e)
        {
            throw new CloudSaveException(L.T($"No se puede leer {file}: {e.Message}"));
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var tmp = $"{FilePath}.{Environment.ProcessId}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_data, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
