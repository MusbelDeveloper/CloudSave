using System.Collections.ObjectModel;
using Avalonia.Controls.Notifications;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CloudSave.Core.Backlog;
using CloudSave.Core.Emulators;
using CloudSave.Core.Localization;
using CloudSave.Core.Services;
using CloudSave.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CloudSave.Desktop.ViewModels;

/// <summary>Un juego del backlog en pantalla.</summary>
public partial class BacklogEntryViewModel : ObservableObject
{
    public BacklogEntryViewModel(BacklogItem item, BacklogViewModel owner, int position)
    {
        Item = item;
        Owner = owner;
        Position = position;
    }

    public BacklogItem Item { get; private set; }
    public BacklogViewModel Owner { get; }
    /// <summary>Puesto en la cola (1 = el siguiente tras el principal).</summary>
    public int Position { get; }
    public string PositionText => $"#{Position}";

    public string Name => Item.Name;
    public string? PlatformName => Owner.PlatformName(Item.Platform);
    public bool IsLocked => Owner.Backlog?.IsLocked(Item) == true;
    public bool IsTimerRunning => Item.SessionStartedUtc != null;
    public string Initials => string.Concat(Name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Take(2).Select(w => char.ToUpperInvariant(w[0])));

    [ObservableProperty]
    private Bitmap? _cover;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayedText), nameof(RemainingText), nameof(Progress), nameof(HasGoal), nameof(GoalText))]
    private TimeSpan _played;

    public bool HasGoal => Item.GoalHours != null;
    public double Progress => Item.GoalHours is { } g and > 0 ? Math.Min(1, Played.TotalHours / g) : 0;
    public string PlayedText => L.T($"{Hours(Played)} jugadas");
    public string GoalText => Item.GoalHours is { } g
        ? (Item.TargetHours != null ? L.T($"Objetivo: {g:0.#} h") : L.T($"Unas {g:0.#} h según IGDB"))
        : L.T("Duración desconocida");
    public string RemainingText => BacklogService.Remaining(Item, Played) is { } left
        ? left == TimeSpan.Zero ? L.T("Ya has pasado la duración estimada: ¡a por el final!") : L.T($"Faltan unas {Hours(left)}")
        : L.T("Pon cuántas horas dura para ver cuánto te falta.");

    public bool HasTrophies => Item.AchievementsTotal > 0;
    public double TrophyProgress => Item.AchievementsTotal > 0 ? (double)Item.AchievementsEarned / Item.AchievementsTotal : 0;
    public string TrophiesText => L.T($"{Item.AchievementsEarned} de {Item.AchievementsTotal} logros · {Item.PointsEarned} de {Item.PointsTotal} puntos");
    public bool HasRetroAchievements => Item.RetroAchievementsId != null;

    public string BeatenText => Item.BeatenUtc is { } t
        ? L.T($"Terminado el {t.ToLocalTime():d} · {Hours(Played)}")
        : "";

    public string TimerText => IsTimerRunning ? L.T("Parar cronómetro") : L.T("Empezar a jugar");

    public static string Hours(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{Math.Max(0, t.Minutes)} min";

    public void Refresh(BacklogItem item, TimeSpan played)
    {
        Item = item;
        Played = played;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>Página «Backlog»: el juego principal, la cola bloqueada y los terminados.</summary>
public partial class BacklogViewModel : ObservableObject
{
    private readonly CoverService _covers;
    private readonly Func<EmulatorCatalog> _catalog;
    private readonly RetroAchievementsClient _ra;
    private readonly IDialogService _dialogs;
    private readonly string _file;
    private IReadOnlyDictionary<string, Playtime> _playtimes = new Dictionary<string, Playtime>();
    private DateTime _playtimesReadUtc = DateTime.MinValue;
    private DateTime _trophiesReadUtc = DateTime.MinValue;
    private readonly Dictionary<string, Bitmap> _coverCache = new();
    private DispatcherTimer? _timer;

    public BacklogViewModel(string file, CoverService covers, Func<EmulatorCatalog> catalog, RetroAchievementsClient ra, IDialogService dialogs)
    {
        _file = file;
        _covers = covers;
        _catalog = catalog;
        _ra = ra;
        _dialogs = dialogs;
        Load();
    }

    public BacklogService? Backlog { get; private set; }

    [ObservableProperty]
    private string? _loadError;

    public string FilePath => _file;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActive), nameof(IsEmpty))]
    private BacklogEntryViewModel? _active;

    public ObservableCollection<BacklogEntryViewModel> Queue { get; } = new();
    public ObservableCollection<BacklogEntryViewModel> Beaten { get; } = new();

    public bool HasActive => Active != null;
    public bool IsEmpty => Backlog != null && Active == null && Beaten.Count == 0;
    public bool HasQueue => Queue.Count > 0;
    public bool HasBeaten => Beaten.Count > 0;
    public bool AllDone => Backlog != null && Active == null && Beaten.Count > 0;

    [ObservableProperty]
    private string _levelText = "";

    [ObservableProperty]
    private string _xpText = "";

    [ObservableProperty]
    private double _levelProgress;

    [ObservableProperty]
    private string _statsText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshTrophiesCommand), nameof(MarkBeatenCommand))]
    private bool _isBusy;

    public string? PlatformName(string? id) => id == null ? null : _catalog().Platform(id)?.Name ?? id;

    private void Load()
    {
        try
        {
            Backlog = new BacklogService(_file);
            LoadError = null;
        }
        catch (CloudSaveException e)
        {
            // No se sobrescribe un archivo que no se ha podido leer: se avisa y se espera a que lo arregle
            Backlog = null;
            LoadError = e.Message + "\n" + L.T("Arregla el archivo (o bórralo para empezar de cero) y pulsa «Recargar».");
        }
        Rebuild();
    }

    /// <summary>Al abrir la página: horas del emulador, trofeos y el reloj del cronómetro.</summary>
    public void Activate()
    {
        _timer ??= CreateTimer();
        _ = RefreshPlaytimesAsync(force: false);
        if (DateTime.UtcNow - _trophiesReadUtc > TimeSpan.FromMinutes(10) && _ra.IsConfigured && Active?.HasRetroAchievements == true)
            _ = RefreshTrophiesCoreAsync(quiet: true);
    }

    private DispatcherTimer CreateTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            if (Active is { IsTimerRunning: true } a && Backlog != null)
                a.Played = Backlog.Played(a.Item, _playtimes);
            if (DateTime.UtcNow - _playtimesReadUtc > TimeSpan.FromMinutes(1))
                _ = RefreshPlaytimesAsync(force: false);
        };
        timer.Start();
        return timer;
    }

    private async Task RefreshPlaytimesAsync(bool force)
    {
        if (!force && DateTime.UtcNow - _playtimesReadUtc < TimeSpan.FromSeconds(30)) return;
        _playtimesReadUtc = DateTime.UtcNow;
        var catalog = _catalog();
        var read = await Task.Run(() => PlaytimeReader.ReadAll(catalog));
        // Sin cambios no se rehace la página: se vería un parpadeo cada minuto y al abrirla
        var same = read.Count == _playtimes.Count &&
                   read.All(p => _playtimes.TryGetValue(p.Key, out var old) && old == p.Value);
        _playtimes = read;
        if (force || !same) Rebuild();
    }

    private void Rebuild()
    {
        Queue.Clear();
        Beaten.Clear();
        if (Backlog == null)
        {
            Active = null;
            NotifyLists();
            return;
        }
        var active = Backlog.Active;
        Active = active == null ? null : Entry(active, 0);
        var i = 1;
        foreach (var item in Backlog.Queue) Queue.Add(Entry(item, i++));
        foreach (var item in Backlog.Beaten) Beaten.Add(Entry(item, 0));

        var level = Backlog.Level(_playtimes);
        LevelText = L.T($"Nivel {level.Level}");
        XpText = L.T($"{level.Xp} XP · {level.XpForNextLevel - level.Xp} XP para el nivel {level.Level + 1}");
        LevelProgress = level.Progress;
        var hours = Backlog.Items.Sum(it => Backlog.Played(it, _playtimes).TotalHours);
        StatsText = L.T($"{Beaten.Count} terminados · {Queue.Count + (Active != null ? 1 : 0)} pendientes · {hours:0} h jugadas en total");
        NotifyLists();
    }

    private void NotifyLists()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasQueue));
        OnPropertyChanged(nameof(HasBeaten));
        OnPropertyChanged(nameof(AllDone));
        OnPropertyChanged(nameof(HasActive));
    }

    private BacklogEntryViewModel Entry(BacklogItem item, int position)
    {
        var entry = new BacklogEntryViewModel(item, this, position) { Played = Backlog!.Played(item, _playtimes) };
        if (_coverCache.TryGetValue(item.Name, out var cover)) entry.Cover = cover;
        else _ = LoadCoverAsync(entry);
        return entry;
    }

    private async Task LoadCoverAsync(BacklogEntryViewModel entry)
    {
        try
        {
            var path = await _covers.GetCoverPathAsync(entry.Name, _catalog().IgdbPlatforms(entry.Item.Platform));
            if (path == null) return;
            var bitmap = await Task.Run(() => new Bitmap(path));
            _coverCache[entry.Name] = bitmap;
            entry.Cover = bitmap;
        }
        catch (Exception) { /* sin portada: iniciales */ }
    }

    // ---------------------------------------------------------------- Comandos

    [RelayCommand]
    private void Reload()
    {
        Load();
        _ = RefreshPlaytimesAsync(force: true);
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        if (Backlog == null) return;
        var editor = new BacklogItemEditorViewModel(_covers, _catalog(), _ra, null);
        if (await _dialogs.ShowBacklogEditorAsync(editor) is not { } item) return;
        var firstGame = Backlog.Active == null;
        if (!Run(() => Backlog.Add(item))) return;
        await SaveChosenCoverAsync(item, editor);
        Rebuild();
        _ = FillIgdbHoursAsync(item);
        _dialogs.Notify(L.T("Backlog"), firstGame
            ? L.T($"«{item.Name}» es tu juego principal. ¡A jugar!")
            : L.T($"«{item.Name}» añadido a la cola. Se desbloqueará cuando termines tu juego principal."), NotificationType.Success);
    }

    [RelayCommand]
    private async Task EditAsync(BacklogEntryViewModel? entry)
    {
        if (Backlog == null || entry == null) return;
        var editor = new BacklogItemEditorViewModel(_covers, _catalog(), _ra, entry.Item);
        if (await _dialogs.ShowBacklogEditorAsync(editor) is not { } item) return;
        var nameChanged = item.Name != entry.Item.Name || item.Platform != entry.Item.Platform;
        if (nameChanged) item.IgdbHours = null;
        if (!Run(() => Backlog.Update(item))) return;
        await SaveChosenCoverAsync(item, editor);
        Rebuild();
        if (nameChanged) _ = FillIgdbHoursAsync(item);
    }

    /// <summary>Si se eligió una sugerencia, se usa su portada y no la primera que se llame igual.</summary>
    private async Task SaveChosenCoverAsync(BacklogItem item, BacklogItemEditorViewModel editor)
    {
        if (editor.ChosenImageId is not { } imageId) return;
        try
        {
            await _covers.SaveCoverAsync(item.Name, imageId);
            _coverCache.Remove(item.Name);
        }
        catch (Exception) { /* sin red: se buscará la habitual al cargar */ }
    }

    /// <summary>Si no hay objetivo propio, pregunta a IGDB cuánto se tarda en terminarlo.</summary>
    private async Task FillIgdbHoursAsync(BacklogItem item)
    {
        if (Backlog == null || item.TargetHours != null || item.IgdbHours != null) return;
        var time = await _covers.GetTimeToBeatAsync(item.Name, _catalog().IgdbPlatforms(item.Platform));
        if (time?.Main is not { } main) return;
        try
        {
            Backlog.SetIgdbHours(item.Id, main.TotalHours);
            Rebuild();
        }
        catch (CloudSaveException) { /* ya no está */ }
    }

    [RelayCommand]
    private void ToggleTimer()
    {
        if (Backlog == null || Active == null) return;
        var id = Active.Item.Id;
        Run(() =>
        {
            if (Active.IsTimerRunning) Backlog.StopTimer(id);
            else Backlog.StartTimer(id);
        });
        Rebuild();
    }

    private bool CanAct() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task MarkBeatenAsync()
    {
        if (Backlog == null || Active == null) return;
        var name = Active.Name;
        if (!await _dialogs.ConfirmAsync(L.T("¿Lo has terminado?"),
                L.T($"Se marcará «{name}» como terminado y se desbloqueará el siguiente juego de la cola. No se puede deshacer desde aquí.")))
            return;
        BeatAndCelebrate(Active.Item.Id, name);
    }

    private void BeatAndCelebrate(string id, string name)
    {
        BacklogItem? next = null;
        if (!Run(() => next = Backlog!.MarkBeaten(id))) return;
        Rebuild();
        _dialogs.Notify(L.T($"¡{name} terminado!"), next != null
            ? L.T($"+{BacklogService.XpPerBeatenGame} XP. Desbloqueado: «{next.Name}».")
            : L.T($"+{BacklogService.XpPerBeatenGame} XP. ¡Has vaciado tu backlog!"), NotificationType.Success);
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task RefreshTrophiesAsync() => RefreshTrophiesCoreAsync(quiet: false);

    private async Task RefreshTrophiesCoreAsync(bool quiet)
    {
        if (Backlog == null || Active?.Item is not { RetroAchievementsId: { } gameId } item) return;
        if (!_ra.IsConfigured)
        {
            if (!quiet) await _dialogs.ShowMessageAsync(L.T("RetroAchievements"),
                L.T("Pon tu usuario y tu clave de la API web de RetroAchievements en Ajustes para ver tus logros."));
            return;
        }
        IsBusy = true;
        _trophiesReadUtc = DateTime.UtcNow;
        try
        {
            var progress = await _ra.GetProgressAsync(gameId);
            Backlog.SetAchievements(item.Id, progress.Earned, progress.Total, progress.PointsEarned, progress.PointsTotal);
            Rebuild();
            // Si RetroAchievements ya lo da por terminado, se desbloquea el siguiente
            if (progress.IsBeaten && Backlog.Active?.Id == item.Id)
            {
                _dialogs.Notify(L.T("RetroAchievements"), L.T("RetroAchievements dice que lo has terminado."), NotificationType.Success);
                BeatAndCelebrate(item.Id, item.Name);
            }
            else if (!quiet)
            {
                _dialogs.Notify(L.T("Logros actualizados"), L.T($"{progress.Earned} de {progress.Total} logros."), NotificationType.Success);
            }
        }
        catch (CloudSaveException e)
        {
            if (!quiet) await _dialogs.ShowMessageAsync(L.T("RetroAchievements"), e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void MoveUp(BacklogEntryViewModel? entry) => Move(entry, -1);

    [RelayCommand]
    private void MoveDown(BacklogEntryViewModel? entry) => Move(entry, 1);

    private void Move(BacklogEntryViewModel? entry, int delta)
    {
        if (Backlog == null || entry == null) return;
        Run(() => Backlog.Move(entry.Item.Id, delta));
        Rebuild();
    }

    [RelayCommand]
    private async Task RemoveAsync(BacklogEntryViewModel? entry)
    {
        if (Backlog == null || entry == null) return;
        if (!Backlog.CanRemove(entry.Item, entry.Played))
        {
            await _dialogs.ShowMessageAsync(L.T("Backlog"),
                L.T("Ya has empezado tu juego principal: termínalo para desbloquear el siguiente."));
            return;
        }
        if (!await _dialogs.ConfirmAsync(L.T("Quitar del backlog"), L.T($"¿Quitar «{entry.Name}» del backlog?")))
            return;
        Run(() => Backlog.Remove(entry.Item.Id, entry.Played));
        Rebuild();
    }

    private bool Run(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (CloudSaveException e)
        {
            _ = _dialogs.ShowMessageAsync(L.T("Backlog"), e.Message);
            return false;
        }
        catch (IOException e)
        {
            _ = _dialogs.ShowMessageAsync(L.T("Backlog"), L.T($"No se ha podido guardar el backlog: {e.Message}"));
            return false;
        }
    }
}
