using CloudSave.Core.Models;
using CloudSave.Core.SaveLocations;
using CloudSave.Core.Sync;
using CloudSave.Core.Services;
using CloudSave.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CloudSave.Core.Localization;

namespace CloudSave.Desktop.ViewModels;

/// <summary>Añadir o modificar un juego (antes Form2).</summary>
public partial class GameEditorViewModel : ObservableObject
{
    private readonly GameService _games;
    private readonly IDialogService _dialogs;
    private readonly CoverService? _covers;
    private readonly long? _id;
    // Portada de la sugerencia elegida (y para qué nombre), para guardarla al aceptar
    private GameSuggestion? _chosen;

    /// <summary>Se dispara para cerrar la ventana; true si hubo cambios.</summary>
    public event Action<bool>? CloseRequested;

    public GameEditorViewModel(GameService games, IDialogService dialogs, GameCardViewModel? existing = null,
        CoverService? covers = null, DriveGame? fromDrive = null, SaveLocationService? locations = null)
    {
        _games = games;
        _dialogs = dialogs;
        _covers = covers;
        _locations = locations;
        SearchGames = SearchGamesAsync;
        if (existing != null)
        {
            _id = existing.Id;
            _originalName = existing.Name;
            _name = existing.Name;
            _path = existing.Path ?? "";
            _pathSave = existing.PathSave ?? "";
            _fileFilter = existing.Game.FileFilter ?? "";
            _syncModeIndex = existing.Game.SyncMode == SyncMode.Manual ? 1 : 0;
            _platform = existing.Game.Platform;
        }
        else if (fromDrive != null)
        {
            // Juego añadido en otro PC: el nombre tiene que ser el de su carpeta en Drive
            _fromDrive = fromDrive;
            _name = fromDrive.Name;
            _pathSave = fromDrive.SuggestedSavePath ?? "";
            // El filtro es el mismo en todos los PCs: sin él se vaciaría la carpeta del emulador
            _fileFilter = fromDrive.FileFilter ?? "";
            _syncModeIndex = fromDrive.Manual ? 1 : 0;
            _platform = fromDrive.Platform;
            if (_pathSave.Length == 0 && _fileFilter.Length == 0) ScheduleDetection(delay: false); // el otro PC es de otro sistema
        }
    }

    // ---------------------------------------------------------------- Archivos del juego y modo

    private readonly string? _platform;

    /// <summary>Patrones de los archivos del juego dentro de la carpeta (vacío: toda la carpeta).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileFilterError))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _fileFilter = "";

    public string? FileFilterError => SaveFilter.Validate(FileFilter);

    public string[] SyncModeOptions { get; } =
    {
        L.T("Automática: el servicio en segundo plano sube y descarga solo"),
        L.T("Manual: solo cuando pulses «Sincronizar» (avisa si cambia la fecha de las partidas)"),
    };

    [ObservableProperty]
    private int _syncModeIndex;

    private GameOptions Options => new(string.IsNullOrWhiteSpace(FileFilter) ? null : FileFilter.Trim(),
        SyncModeIndex == 1 ? SyncMode.Manual : SyncMode.Automatic, _platform);

    private readonly DriveGame? _fromDrive;
    public bool IsFromDrive => _fromDrive != null;
    public bool CanEditName => !IsFromDrive;

    public string PathSaveHint => _fromDrive switch
    {
        { SuggestedSavePath: not null } =>
            L.T("Es la carpeta que usa tu otro PC. Compruébala: el juego puede guardar en otro sitio en este equipo."),
        not null => L.T("Elige dónde guarda este juego las partidas en este PC."),
        _ => L.T("Puedes usar ~ para tu carpeta personal. Es la carpeta que se sincroniza."),
    };

    public bool IsNew => _id == null;
    public string Title => IsNew ? L.T("Añadir juego · CloudSave") : L.T("Editar juego · CloudSave");
    public string Heading => _fromDrive != null ? L.T($"Añadir «{_fromDrive.Name}» a este PC")
        : IsNew ? L.T("Añadir juego") : L.T($"Editar «{_originalName}»");
    private readonly string _originalName = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _name = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _path = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _pathSave = "";

    [ObservableProperty]
    private string? _error;

    // ---------------------------------------------------------------- Sugerencias de IGDB

    public bool CanSuggest => _covers?.IsConfigured == true;
    public string NameHint => IsFromDrive
        ? L.T("Es el nombre de su carpeta en Google Drive: así este PC usa las partidas que ya subiste.")
        : CanSuggest
            ? L.T("Escribe y elige el juego en la lista: así se usa su nombre exacto y su portada.")
            : L.T("Se usa para buscar la portada y nombrar la carpeta en Drive.");

    /// <summary>Lo llama el cuadro de nombre mientras se escribe.</summary>
    public Func<string?, CancellationToken, Task<IEnumerable<object>>> SearchGames { get; }

    private async Task<IEnumerable<object>> SearchGamesAsync(string? text, CancellationToken ct)
    {
        if (_covers == null || IsFromDrive || string.IsNullOrWhiteSpace(text)) return [];
        var results = (await _covers.SearchAsync(text, ct)).Select(s => new GameSuggestionViewModel(s)).ToList();
        foreach (var r in results)
            _ = r.LoadThumbAsync(ct);
        return results;
    }

    [ObservableProperty]
    private object? _selectedSuggestion;

    partial void OnSelectedSuggestionChanged(object? value)
    {
        if (value is not GameSuggestionViewModel s) return;
        _chosen = s.Suggestion;
        Name = s.Name;
    }

    // ---------------------------------------------------------------- Carpeta de partidas detectada

    private readonly SaveLocationService? _locations;
    private CancellationTokenSource? _detection;
    // Lo que se puso solo: si el usuario no lo ha cambiado, se puede sustituir al cambiar el nombre
    private string? _autoFilledPath;

    /// <summary>Lo que se sabe de la carpeta de partidas del juego (null si nada).</summary>
    [ObservableProperty]
    private string? _detectedText;

    /// <summary>Carpeta habitual que aún no existe en este PC, para el botón «Usar esta».</summary>
    [ObservableProperty]
    private string? _detectedPath;

    partial void OnNameChanged(string value) => ScheduleDetection(delay: true);

    private bool CanReplacePathSave => string.IsNullOrWhiteSpace(PathSave) || PathSave == _autoFilledPath;

    private void ScheduleDetection(bool delay)
    {
        if (_locations == null || !IsNew) return;
        _detection?.Cancel();
        _detection = new CancellationTokenSource();
        _ = DetectAsync(Name, delay, _detection.Token);
    }

    private async Task DetectAsync(string name, bool delay, CancellationToken ct)
    {
        try
        {
            if (delay) await Task.Delay(600, ct); // mientras se escribe, solo cuando se para
            if (!CanReplacePathSave || string.IsNullOrWhiteSpace(name))
            {
                DetectedText = DetectedPath = null;
                return;
            }
            DetectedText = L.T("Buscando dónde guarda las partidas…");
            DetectedPath = null;
            var result = await _locations!.FindAsync(name, ct);
            ct.ThrowIfCancellationRequested();
            ShowDetection(result);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            DetectedText = DetectedPath = null; // proponer una carpeta nunca es imprescindible
        }
    }

    private void ShowDetection(SaveLocationResult? result)
    {
        DetectedText = DetectedPath = null;
        var best = result?.Guesses.FirstOrDefault();
        if (!CanReplacePathSave) return; // el usuario ha escrito una mientras se buscaba
        if (best == null)
        {
            if (PathSave == _autoFilledPath) PathSave = "";
            _autoFilledPath = null;
            return;
        }

        var shown = ForDisplay(best.Path);
        var cloud = DescribeCloud(result!.CloudStores);
        if (best.Exists)
        {
            _autoFilledPath = shown;
            PathSave = shown;
            DetectedText = (best.ViaProton
                               ? L.T("Carpeta encontrada en el prefijo de Proton de Steam con los datos de PCGamingWiki. Compruébala antes de guardar.")
                               : L.T("Carpeta encontrada en este PC con los datos de PCGamingWiki. Compruébala antes de guardar."))
                           + cloud;
        }
        else
        {
            if (PathSave == _autoFilledPath) PathSave = "";
            _autoFilledPath = null;
            DetectedPath = shown;
            DetectedText = L.T($"Este juego suele guardar en {shown}, pero aún no existe en este PC (¿has jugado ya aquí?).") + cloud;
        }
    }

    [RelayCommand]
    private void UseDetected()
    {
        if (DetectedPath == null) return;
        PathSave = DetectedPath;
        _autoFilledPath = DetectedPath;
        DetectedPath = null;
        DetectedText = L.T("Si el juego aún no ha guardado nada, CloudSave descargará aquí las partidas de la nube.");
    }

    private static string DescribeCloud(IReadOnlyList<string> stores)
    {
        if (stores.Count == 0) return "";
        var names = stores.Select(s => s switch
        {
            "steam" => "Steam", "gog" => "GOG", "epic" => "Epic", "origin" => "EA", "uplay" => "Ubisoft Connect",
            _ => char.ToUpperInvariant(s[0]) + s[1..],
        }).ToList();
        var list = names.Count == 1 ? names[0] : string.Join(", ", names.SkipLast(1)) + " " + L.T("y") + " " + names[^1];
        return L.T($" Ten en cuenta que en {list} ya tiene nube propia.");
    }

    /// <summary>Con ~ en lugar de la carpeta personal (en Linux), como se suele escribir.</summary>
    private static string ForDisplay(string path)
    {
        if (OperatingSystem.IsWindows()) return path;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('/');
        return home.Length > 0 && path.StartsWith(home + "/", StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DeleteCommand))]
    private bool _isBusy;

    // La carpeta del juego es opcional: lo que se sincroniza es la de partidas
    private bool CanSave() => !IsBusy && !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(PathSave) &&
                              FileFilterError == null;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        await RunAsync(async () =>
        {
            if (IsNew)
                await _games.AddGameAsync(Name, Path, PathSave, Options);
            else
                await _games.UpdateGameAsync(_id!.Value, Name, Path, PathSave, Options);
            await SaveChosenCoverAsync();
            CloseRequested?.Invoke(true);
        });
    }

    /// <summary>Si se eligió una sugerencia (y no se cambió el nombre después), se guarda su portada.</summary>
    private async Task SaveChosenCoverAsync()
    {
        if (_covers == null || _chosen?.ImageId == null || _chosen.Name != Name.Trim()) return;
        try
        {
            await _covers.SaveCoverAsync(_chosen.Name, _chosen.ImageId);
        }
        catch (Exception) { /* sin portada: se buscará la habitual al cargar */ }
    }

    private bool CanDelete() => !IsNew && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync()
    {
        if (!await _dialogs.ConfirmAsync(L.T("Borrar juego"), L.T($"¿Borrar \"{Name}\" de CloudSave?")))
            return;
        var alsoDrive = await _dialogs.ConfirmAsync(L.T("Borrar juego"),
            L.T("¿Borrar también su carpeta (y las partidas subidas) de Google Drive?"));

        await RunAsync(async () =>
        {
            await _games.DeleteGameAsync(_id!.Value, alsoDrive);
            CloseRequested?.Invoke(true);
        });
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(false);

    [RelayCommand]
    private async Task BrowsePathAsync()
    {
        var folder = await _dialogs.PickFolderAsync(L.T("Carpeta del juego"), Path);
        if (folder != null) Path = folder;
    }

    [RelayCommand]
    private async Task BrowsePathSaveAsync()
    {
        var folder = await _dialogs.PickFolderAsync(L.T("Carpeta de partidas guardadas"), PathSave);
        if (folder != null) PathSave = folder;
    }

    private async Task RunAsync(Func<Task> action)
    {
        Error = null;
        IsBusy = true;
        try
        {
            await action();
        }
        catch (CloudSaveException e)
        {
            Error = e.Message;
        }
        catch (Exception e)
        {
            Error = L.T($"Error: {e.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }
}
