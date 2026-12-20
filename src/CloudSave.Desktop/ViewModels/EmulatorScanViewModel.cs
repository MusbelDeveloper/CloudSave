using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CloudSave.Core.Emulators;
using CloudSave.Core.Localization;
using CloudSave.Core.Models;
using CloudSave.Core.Services;
using CloudSave.Core.Sync;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CloudSave.Desktop.ViewModels;

/// <summary>Un juego encontrado en la carpeta de un emulador.</summary>
public partial class EmulatorGameItem : ObservableObject
{
    public EmulatorGameItem(EmulatorGame game, string? platformName, bool alreadyAdded)
    {
        Game = game;
        PlatformName = platformName;
        AlreadyAdded = alreadyAdded;
        _name = game.Name;
        _isSelected = false;
        _isManual = game.ManualByDefault;
    }

    public EmulatorGame Game { get; }
    public string? PlatformName { get; }
    public bool AlreadyAdded { get; }
    public bool CanAdd => !AlreadyAdded;

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isManual;

    [ObservableProperty]
    private Bitmap? _cover;

    [ObservableProperty]
    private string? _error;

    public string Initials => string.Concat(Name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Take(2).Select(w => char.ToUpperInvariant(w[0])));

    public string Detail
    {
        get
        {
            var parts = new List<string> { Game.EmulatorName };
            if (PlatformName != null) parts.Add(PlatformName);
            parts.Add(Game.FileCount == 1 ? L.T("1 archivo") : L.T($"{Game.FileCount} archivos"));
            parts.Add(Size(Game.Bytes));
            if (Game.LastWriteUtc is { } t) parts.Add(L.T($"jugado {GameCardViewModel.Relative(t.ToLocalTime())}"));
            return string.Join(" · ", parts);
        }
    }

    public string Location => Game.FileFilter == null ? Game.SavePath : $"{Game.SavePath} → {Game.FileFilter}";

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };
}

/// <summary>Ventana «Buscar juegos de emuladores».</summary>
public partial class EmulatorScanViewModel : ObservableObject
{
    private readonly GameService _games;
    private readonly CoverService _covers;
    private readonly EmulatorCatalog _catalog;
    private readonly IReadOnlyList<Videogame> _existing;

    /// <summary>Se dispara para cerrar la ventana; true si se añadió algún juego.</summary>
    public event Action<bool>? CloseRequested;

    public EmulatorScanViewModel(GameService games, CoverService covers, EmulatorCatalog catalog, IReadOnlyList<Videogame> existing)
    {
        _games = games;
        _covers = covers;
        _catalog = catalog;
        _existing = existing;
    }

    public ObservableCollection<EmulatorGameItem> Items { get; } = new();

    public string? ConfigError => _catalog.UserError;
    public bool HasConfigError => ConfigError != null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddSelectedCommand), nameof(ScanCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private bool _isEmpty;

    private bool _added;

    [RelayCommand(CanExecute = nameof(CanRun))]
    public async Task ScanAsync()
    {
        IsBusy = true;
        StatusText = L.T("Buscando emuladores en este PC…");
        Items.Clear();
        try
        {
            var results = await Task.Run(() => EmulatorScanner.Scan(_catalog));
            foreach (var result in results)
                foreach (var game in result.Games.OrderByDescending(g => g.LastWriteUtc ?? DateTime.MinValue))
                    Items.Add(new EmulatorGameItem(game, _catalog.Platform(game.Platform)?.Name, IsAdded(game)));

            var emulators = results.Select(r => r.Emulator.Name).Distinct().ToList();
            IsEmpty = Items.Count == 0;
            StatusText = emulators.Count == 0
                ? L.T("No se ha encontrado ningún emulador en este PC. Si usas uno en otra carpeta, añádela en Ajustes → Emuladores.")
                : L.T($"Emuladores encontrados: {string.Join(", ", emulators)}. Elige los juegos que quieres guardar en la nube.");
            _ = LoadCoversAsync(Items.ToList());
        }
        catch (Exception e)
        {
            StatusText = L.T($"No se ha podido buscar: {e.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanRun() => !IsBusy;

    private bool IsAdded(EmulatorGame game)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return _existing.Any(g =>
            string.Equals(g.Name, game.Name, StringComparison.OrdinalIgnoreCase) ||
            (g.PathSave != null &&
             string.Equals(Normalize(SaveSyncService.ExpandPath(g.PathSave)), Normalize(game.SavePath), comparison) &&
             string.Equals(g.FileFilter ?? "", game.FileFilter ?? "", comparison)));
    }

    private static string Normalize(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd('/', '\\'); }
        catch (Exception) { return path; }
    }

    private async Task LoadCoversAsync(IReadOnlyList<EmulatorGameItem> items)
    {
        if (!_covers.IsConfigured) return;
        using var throttle = new SemaphoreSlim(4);
        await Task.WhenAll(items.Select(async item =>
        {
            await throttle.WaitAsync();
            try
            {
                var path = await _covers.GetCoverPathAsync(item.Name, _catalog.IgdbPlatforms(item.Game.Platform));
                if (path != null) item.Cover = await Task.Run(() => new Bitmap(path));
            }
            catch (Exception) { /* sin portada: iniciales */ }
            finally { throttle.Release(); }
        }));
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task AddSelectedAsync()
    {
        var selected = Items.Where(i => i.IsSelected && i.CanAdd).ToList();
        if (selected.Count == 0)
        {
            StatusText = L.T("Marca al menos un juego.");
            return;
        }
        IsBusy = true;
        var failed = 0;
        try
        {
            foreach (var item in selected)
            {
                StatusText = L.T($"Añadiendo {item.Name}…");
                item.Error = null;
                try
                {
                    var options = new GameOptions(item.Game.FileFilter, item.IsManual ? SyncMode.Manual : SyncMode.Automatic, item.Game.Platform);
                    await _games.AddGameAsync(item.Name, null, ForDisplay(item.Game.SavePath), options);
                    item.IsSelected = false;
                    _added = true;
                }
                catch (CloudSaveException e)
                {
                    item.Error = e.Message;
                    failed++;
                }
                catch (Exception e) when (!GoogleDriveService.IsSessionRejected(e))
                {
                    item.Error = L.T($"Error: {e.Message}");
                    failed++;
                }
            }
        }
        finally
        {
            IsBusy = false;
        }
        if (failed == 0)
            CloseRequested?.Invoke(true);
        else
            StatusText = L.T("Algunos juegos no se han podido añadir: mira el mensaje de cada uno.");
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(_added);

    /// <summary>Con ~ en lugar de la carpeta personal (Linux y macOS), para que valga en otros PCs.</summary>
    private static string ForDisplay(string path)
    {
        if (OperatingSystem.IsWindows()) return path;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('/');
        return home.Length > 0 && path.StartsWith(home + "/", StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
    }
}
