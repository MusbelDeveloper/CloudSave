using Avalonia.Threading;
using CloudSave.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CloudSave.Desktop.ViewModels;

/// <summary>
/// Tarjeta de memoria con pantallita de cristal líquido de la barra lateral. Tiene tres
/// pantallas que pasan solas cada pocos segundos o con sus botones: las partidas (cuántas
/// están al día), el juego principal del backlog y un reloj.
/// </summary>
public sealed partial class MemoryCardViewModel : ObservableObject
{
    public const int Pages = 3;
    private static readonly TimeSpan AutoAdvance = TimeSpan.FromSeconds(8);

    private readonly Func<IReadOnlyCollection<GameCardViewModel>> _games;
    private readonly Func<bool> _driveConnected;
    private readonly BacklogViewModel _backlog;
    private readonly Func<DateTime> _now;
    private DispatcherTimer? _timer;
    private DateTime _lastPageChange;

    public MemoryCardViewModel(Func<IReadOnlyCollection<GameCardViewModel>> games, Func<bool> driveConnected,
        BacklogViewModel backlog, Func<DateTime>? now = null)
    {
        _games = games;
        _driveConnected = driveConnected;
        _backlog = backlog;
        _now = now ?? (() => DateTime.Now);
        _lastPageChange = _now();
        Refresh();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSavesPage), nameof(IsPlayingPage), nameof(IsClockPage))]
    private int _page;

    public bool IsSavesPage => Page == 0;
    public bool IsPlayingPage => Page == 1;
    public bool IsClockPage => Page == 2;

    // ------------------------------------------------------------ Pantalla 1: partidas
    [ObservableProperty] private string _savesCount = "0/0";
    [ObservableProperty] private string _savesStatus = "";
    [ObservableProperty] private bool _savesAllGood;

    // ------------------------------------------------------------ Pantalla 2: juego principal
    [ObservableProperty] private bool _hasMainGame;
    [ObservableProperty] private string _mainGameName = "";
    [ObservableProperty] private string _mainGameHours = "";
    [ObservableProperty] private double _mainGameProgress;

    // ------------------------------------------------------------ Pantalla 3: reloj
    [ObservableProperty] private string _clock = "00:00";
    [ObservableProperty] private string _date = "";

    /// <summary>Arranca el reloj de la tarjeta (una vez por segundo).</summary>
    public void Start()
    {
        if (_timer != null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    /// <summary>Un segundo: refresca los datos y pasa de pantalla si toca.</summary>
    public void Tick()
    {
        if (_now() - _lastPageChange >= AutoAdvance) Go(+1);
        Refresh();
    }

    [RelayCommand]
    private void Next() => Go(+1);

    [RelayCommand]
    private void Previous() => Go(-1);

    private void Go(int step)
    {
        Page = ((Page + step) % Pages + Pages) % Pages;
        _lastPageChange = _now();
    }

    public void Refresh()
    {
        var now = _now();
        Clock = now.ToString("HH:mm");
        Date = now.ToString("d");

        var games = _games();
        var synced = games.Count(g => g.IsSynced);
        SavesCount = $"{synced}/{games.Count}";
        var pending = games.Count - synced;
        SavesAllGood = _driveConnected() && pending == 0 && games.Count > 0;
        SavesStatus = !_driveConnected() ? L.T("SIN DRIVE")
            : games.Count == 0 ? L.T("SIN PARTIDAS")
            : pending == 0 ? L.T("TODO AL DÍA")
            : L.T($"{pending} POR SINCRONIZAR");

        var active = _backlog.Active;
        HasMainGame = active != null;
        MainGameName = active?.Name ?? L.T("SIN JUEGO PRINCIPAL");
        MainGameHours = active?.PlayedText ?? "";
        MainGameProgress = active?.Progress ?? 0;
    }
}
