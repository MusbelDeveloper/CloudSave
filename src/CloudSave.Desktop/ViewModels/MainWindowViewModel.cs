using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Notifications;
using Avalonia.Styling;
using Avalonia.Threading;
using CloudSave.Core.Backlog;
using CloudSave.Core.Localization;
using CloudSave.Core.Configuration;
using CloudSave.Core.Emulators;
using CloudSave.Core.SaveLocations;
using CloudSave.Core.Services;
using CloudSave.Core.Sync;
using CloudSave.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CloudSave.Desktop.ViewModels;

/// <summary>Ventana principal.</summary>
public partial class MainWindowViewModel : ObservableObject
{
    private static readonly TimeSpan WorkerAliveWindow = TimeSpan.FromMinutes(1);

    private readonly GameService _games;
    private readonly CoverService _covers;
    // Propone la carpeta de partidas al añadir un juego (manifiesto de Ludusavi, con caché)
    private readonly SaveLocationService _locations = new();
    private readonly IDialogService _dialogs;
    private readonly CloudSaveOptions _options;
    private readonly SaveSyncService _sync;
    private readonly SyncStatusStore _status;
    private readonly UiSettings _ui;
    private readonly BackgroundSync _background;
    private readonly List<GameCardViewModel> _all = new();
    private DispatcherTimer? _statusTimer;
    private EmulatorCatalog _catalog;

    public MainWindowViewModel(GameService games, CoverService covers, IDialogService dialogs,
        CloudSaveOptions options, SaveSyncService sync, SyncStatusStore status, UiSettings ui,
        BackgroundSync? background = null)
    {
        _background = background ?? BackgroundSync.Create();
        _isBackgroundEnabled = _background.IsEnabled;
        _games = games;
        _covers = covers;
        _dialogs = dialogs;
        _options = options;
        _sync = sync;
        _status = status;
        _ui = ui;
        _themeIndex = ui.Theme;
        _languageIndex = Array.IndexOf(LanguageCodes, ui.Language) is var i and >= 0 ? i : 0;
        _checkForUpdates = ui.CheckForUpdates;
        ApplyTheme(ui.Theme);
        // Con «Según el sistema», el botón día/noche sigue al tema del sistema
        if (Application.Current is { } app)
            app.ActualThemeVariantChanged += (_, _) => ThemeShown();
        _catalog = EmulatorCatalog.Load(options.Emulators);
        Backlog = new BacklogViewModel(BacklogService.DefaultFile(options.Backlog), covers, () => _catalog, _ra, dialogs);
        MemoryCard = new MemoryCardViewModel(() => _all, () => IsDriveConnected, Backlog);
        _raUser = _ra.Account?.User ?? "";
        _games.Drive.LoginUrlReady = url => Dispatcher.UIThread.Post(() => LoginUrl = url);
    }

    // ---------------------------------------------------------------- Páginas

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLibraryPage), nameof(IsListPage), nameof(IsBacklogPage), nameof(IsSettingsPage),
        nameof(PageTitle), nameof(ShowSearch))]
    private int _selectedPage;

    public bool IsLibraryPage => SelectedPage == 0;
    public bool IsListPage => SelectedPage == 1;
    public bool IsBacklogPage => SelectedPage == 2;
    public bool IsSettingsPage => SelectedPage == 3;
    public bool ShowSearch => SelectedPage is 0 or 1;
    public string PageTitle => SelectedPage switch
    {
        0 => L.T("Biblioteca"), 1 => L.T("Lista"), 2 => L.T("Backlog"), _ => L.T("Ajustes"),
    };

    partial void OnSelectedPageChanged(int value)
    {
        if (value == 2) Backlog.Activate();
    }

    [RelayCommand]
    private void GoToSettings() => SelectedPage = 3;

    // ---------------------------------------------------------------- Backlog y RetroAchievements

    private readonly RetroAchievementsClient _ra = new();

    /// <summary>Página «Backlog».</summary>
    public BacklogViewModel Backlog { get; }

    [ObservableProperty]
    private string _raUser = "";

    [ObservableProperty]
    private string _raKey = "";

    public bool HasRaAccount => _ra.IsConfigured;
    public string RaStatusText => _ra.Account is { } a
        ? L.T($"Conectado como {a.User}.")
        : L.T("Sin cuenta: no se muestran logros.");

    [RelayCommand]
    private async Task SaveRaAccountAsync()
    {
        try
        {
            // La clave guardada no se muestra: si el cuadro está vacío, se conserva la que había
            var key = RaKey.Trim().Length > 0 ? RaKey : _ra.Account?.ApiKey ?? "";
            _ra.SaveAccount(new RetroAchievementsAccount(RaUser, key));
            RaKey = "";
            OnPropertyChanged(nameof(HasRaAccount));
            OnPropertyChanged(nameof(RaStatusText));
            _dialogs.Notify(L.T("RetroAchievements"), RaStatusText, NotificationType.Success);
        }
        catch (CloudSaveException e)
        {
            await _dialogs.ShowMessageAsync(L.T("RetroAchievements"), e.Message);
        }
    }

    [RelayCommand]
    private void RemoveRaAccount()
    {
        _ra.SaveAccount(null);
        RaUser = RaKey = "";
        OnPropertyChanged(nameof(HasRaAccount));
        OnPropertyChanged(nameof(RaStatusText));
    }

    // ---------------------------------------------------------------- Juegos y búsqueda

    /// <summary>Juegos visibles (filtrados por la búsqueda).</summary>
    public ObservableCollection<GameCardViewModel> Games { get; } = new();

    [ObservableProperty]
    private string _searchText = "";

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(NoResults))]
    private bool _isLoaded;

    public bool IsEmpty => IsLoaded && _all.Count == 0;
    public bool NoResults => IsLoaded && _all.Count > 0 && Games.Count == 0;

    [ObservableProperty]
    private string _summary = "";

    [ObservableProperty]
    private GameCardViewModel? _selectedGame;

    private void ApplyFilter()
    {
        var term = SearchText.Trim();
        var visible = term.Length == 0
            ? _all
            : _all.Where(g => g.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)).ToList();
        Games.Clear();
        foreach (var g in visible) Games.Add(g);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(NoResults));
    }

    private void UpdateSummary()
    {
        var parts = new List<string> { _all.Count == 1 ? L.T("1 juego") : L.T($"{_all.Count} juegos") };
        var conflicts = _all.Count(g => g.IsConflict);
        var errors = _all.Count(g => g.IsError);
        var pending = _all.Count(g => g.IsNotUploaded);
        var changed = _all.Count(g => g.IsPending);
        if (conflicts > 0) parts.Add(conflicts == 1 ? L.T("1 conflicto") : L.T($"{conflicts} conflictos"));
        if (errors > 0) parts.Add(errors == 1 ? L.T("1 con error") : L.T($"{errors} con error"));
        if (pending > 0) parts.Add(L.T($"{pending} sin subir"));
        if (changed > 0) parts.Add(changed == 1 ? L.T("1 con cambios sin sincronizar") : L.T($"{changed} con cambios sin sincronizar"));
        Summary = string.Join(" · ", parts);
    }

    // ---------------------------------------------------------------- Estado general

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectDriveCommand), nameof(DisconnectDriveCommand),
        nameof(AddCommand), nameof(ScanEmulatorsCommand), nameof(ResetAllCommand), nameof(SyncAllCommand), nameof(SyncCommand),
        nameof(ForceUploadCommand), nameof(ForceDownloadCommand), nameof(SwitchAccountCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectDriveCommand), nameof(DisconnectDriveCommand), nameof(SwitchAccountCommand))]
    [NotifyPropertyChangedFor(nameof(DriveStatusText))]
    private bool _isDriveConnected;

    public string DriveStatusText => IsDriveConnected ? L.T("Google Drive conectado") : L.T("Google Drive desconectado");

    [ObservableProperty]
    private string _busyText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WorkerStatusText))]
    private bool _isWorkerAlive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WorkerStatusText))]
    private DateTime? _workerLastSeen;

    public string WorkerStatusText => IsWorkerAlive
        ? L.T("Servicio en segundo plano activo")
        : WorkerLastSeen is { } t
            ? L.T($"Servicio detenido (visto {GameCardViewModel.Relative(t.ToLocalTime())})")
            : IsBackgroundEnabled ? L.T("Servicio en segundo plano arrancando…") : L.T("Segundo plano desactivado");

    public string AppVersion => "CloudSave " + UpdateService.CurrentVersion;

    // ---------------------------------------------------------------- Versiones nuevas

    private readonly UpdateService _updates = new();
    private readonly UpdateInstaller? _installer = UpdateInstaller.Create();
    private CancellationTokenSource? _updateCancel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(UpdateText), nameof(UpdateButtonText))]
    private AvailableUpdate? _availableUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateText))]
    private bool _isUpdating;

    /// <summary>Ya descargada: se está instalando y no se puede cancelar.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateText))]
    private bool _isInstallingUpdate;

    /// <summary>De 0 a 1.</summary>
    [ObservableProperty]
    private double _updateProgress;

    public string UpdateButtonText => _installer != null && AvailableUpdate?.Package != null ? L.T("Actualizar") : L.T("Descargar");

    public bool HasUpdate => AvailableUpdate != null;
    public string UpdateText => AvailableUpdate is { } u
        ? IsInstallingUpdate ? L.T($"Instalando CloudSave {u.Version}…")
        : IsUpdating ? L.T($"Descargando CloudSave {u.Version}…")
        : L.T($"Hay una versión nueva de CloudSave: la {u.Version} (tienes la {UpdateService.CurrentVersion}).")
        : "";

    [ObservableProperty]
    private bool _checkForUpdates;

    partial void OnCheckForUpdatesChanged(bool value)
    {
        _ui.CheckForUpdates = value;
        _ui.Save();
        if (value) _ = CheckUpdatesAsync();
        else if (!IsUpdating) AvailableUpdate = null;
    }

    private async Task CheckUpdatesAsync()
    {
        if (!CheckForUpdates) return;
        _installer?.CleanUp();
        var update = await _updates.CheckAsync(_installer?.PackageSuffix);
        if (CheckForUpdates && !IsUpdating) AvailableUpdate = update;
    }

    /// <summary>Botón del aviso: instala la versión nueva si se puede; si no, abre su página.</summary>
    [RelayCommand]
    private async Task ApplyUpdateAsync()
    {
        if (AvailableUpdate is not { } update || IsUpdating) return;
        if (_installer is not { } installer || update.Package is not { } package)
        {
            OpenUpdatePage(update.Url);
            return;
        }

        var megabytes = Math.Max(1, (int)Math.Round(package.Size / 1e6));
        if (!await _dialogs.ConfirmAsync(L.T("Actualizar CloudSave"),
                L.T($"Se descargará la versión {update.Version} ({megabytes} MB) y CloudSave se cerrará y se volverá a abrir. Tus juegos y ajustes se conservan.\n\n¿Actualizar ahora?")))
            return;

        using var cancel = _updateCancel = new CancellationTokenSource();
        UpdateProgress = 0;
        IsUpdating = true;
        string? file = null;
        try
        {
            file = installer.NewDownloadPath();
            await _updates.DownloadAsync(package, file, new Progress<double>(p => UpdateProgress = p), cancel.Token);
            // Reiniciar cortaría una sincronización a medias o perdería lo escrito en otra ventana
            var desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            while (IsBusy || desktop?.Windows.Count(w => w.IsVisible) > 1) await Task.Delay(300, cancel.Token);
            IsInstallingUpdate = true;

            installer.Install(file);
            // En Windows, el instalador para el servicio y CloudSave lo arranca al abrirse
            if (!OperatingSystem.IsWindows())
            {
                try { await _background.RestartAsync(); }
                catch (Exception) { /* seguirá con la versión anterior hasta el próximo inicio de sesión */ }
            }
            installer.Relaunch(file);
            desktop?.Shutdown();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // Lo ha cancelado el usuario
            if (file != null) UpdateInstaller.TryDelete(file);
        }
        catch (Exception e)
        {
            if (file != null) UpdateInstaller.TryDelete(file);
            var reason = e is OperationCanceledException ? L.T("La descarga se ha quedado parada.") : e.Message;
            if (await _dialogs.ConfirmAsync(L.T("No se ha podido actualizar"),
                    L.T($"{reason}\n\n¿Abrir la página de descarga para hacerlo a mano?")))
                OpenUpdatePage(update.Url);
        }
        finally
        {
            _updateCancel = null;
            IsUpdating = false;
            IsInstallingUpdate = false;
        }
    }

    [RelayCommand]
    private void CancelUpdate() => _updateCancel?.Cancel();

    private void OpenUpdatePage(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _dialogs.Notify(L.T("Versión nueva"), L.T($"No se ha podido abrir el navegador. Descárgala desde:\n{url}"), NotificationType.Warning);
        }
    }

    [RelayCommand]
    private void DismissUpdate() => AvailableUpdate = null;

    public bool IsGoogleConfigured => _options.Google.IsConfigured;
    public bool ShowSetupBanner => !_options.Google.IsConfigured;

    // Ajustes
    public string SettingsFile => AppPaths.SettingsFile;
    public string DatabaseFile => AppPaths.DatabaseFile;
    public string BackupsFolder => Path.Combine(AppPaths.DataDir, "backups");
    public string SyncPolicy =>
        L.T($"Se guardan las {_options.Sync.KeepVersions} últimas copias de cada juego en Drive y {_options.Sync.KeepLocalBackups} copias locales antes de cada restauración.");
    public string WorkerPolicy =>
        L.T($"Sube las partidas {_options.Worker.QuietSeconds} s después del último cambio y revisa todos los juegos cada {_options.Worker.IntervalMinutes} min.");

    // ---------------------------------------------------------------- Tema

    public string[] ThemeOptions { get; } = { L.T("Según el sistema"), L.T("Claro"), L.T("Oscuro") };

    [ObservableProperty]
    private int _themeIndex;

    // ---------------------------------------------------------------- Idioma

    private static readonly string[] LanguageCodes = { "", L.Spanish, L.English, L.Japanese };
    public string[] LanguageOptions { get; } = { L.T("Según el sistema"), "Español", "English", "日本語" };

    [ObservableProperty]
    private int _languageIndex;

    partial void OnLanguageIndexChanged(int value)
    {
        if (value < 0 || value >= LanguageCodes.Length) return;
        _ui.Language = LanguageCodes[value];
        _ui.Save();
        _dialogs.Notify(L.T("Idioma"), L.T("Se aplicará la próxima vez que abras CloudSave."));
    }

    partial void OnThemeIndexChanged(int value)
    {
        ApplyTheme(value);
        _ui.Theme = value;
        _ui.Save();
        ThemeShown();
    }

    private void ThemeShown()
    {
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(ThemeToggleText));
    }

    /// <summary>El tema que se ve ahora es el oscuro (elegido o el del sistema).</summary>
    public bool IsDarkTheme => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    public string ThemeToggleText => IsDarkTheme ? L.T("Modo día") : L.T("Modo noche");

    /// <summary>Botón día/noche: pasa al tema contrario del que se ve.</summary>
    [RelayCommand]
    private void ToggleTheme() => ThemeIndex = IsDarkTheme ? 1 : 2;

    private static void ApplyTheme(int index)
    {
        if (Application.Current is { } app)
            app.RequestedThemeVariant = index switch { 1 => ThemeVariant.Light, 2 => ThemeVariant.Dark, _ => ThemeVariant.Default };
    }

    // ---------------------------------------------------------------- Carga

    /// <summary>Tarjeta de memoria con pantallita de la barra lateral.</summary>
    public MemoryCardViewModel MemoryCard { get; }

    public async Task InitializeAsync()
    {
        MemoryCard.Start();
        await RunAsync(L.T("Cargando…"), async () =>
        {
            await _games.InitializeAsync();
            // Sin llamadas de red al arrancar: solo se mira si hay sesión y carpeta guardadas
            IsDriveConnected = _games.Drive.HasStoredToken && await _games.HasRootFolderAsync();
            await LoadGamesAsync();
        });
        _ = LoadAccountAsync();
        _ = CheckUpdatesAsync();
        _ = LoadDriveOnlyGamesAsync();
        try
        {
            await _background.RefreshAsync();
        }
        catch (Exception e)
        {
            _dialogs.Notify(L.T("Servicio en segundo plano"), e.Message, NotificationType.Warning);
        }
        RefreshStatuses();

        // El servicio puede sincronizar en cualquier momento: se refleja cada pocos segundos
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _statusTimer.Tick += (_, _) => RefreshStatuses();
        _statusTimer.Start();
    }

    private async Task LoadGamesAsync()
    {
        var list = await _games.GetGamesAsync();
        var statuses = _status.GetAll();

        // Se conservan las portadas ya cargadas
        var oldCovers = _all.Where(c => c.Cover != null).ToDictionary(c => c.Name, c => c.Cover);
        _all.Clear();
        foreach (var game in list)
        {
            var card = new GameCardViewModel(game, this, statuses.GetValueOrDefault(game.Id));
            if (oldCovers.TryGetValue(game.Name, out var cover)) card.Cover = cover;
            _all.Add(card);
        }
        IsLoaded = true;
        ApplyFilter();
        UpdateSummary();

        _ = LoadCoversAsync(_all.Where(c => c.Cover == null).ToList());
        _lastChangesCheck = DateTime.MinValue; // tarjetas nuevas: se vuelve a mirar si hay cambios
    }

    private async Task LoadCoversAsync(IReadOnlyList<GameCardViewModel> cards)
    {
        using var throttle = new SemaphoreSlim(4); // como mucho 4 descargas a la vez
        await Task.WhenAll(cards.Select(async card =>
        {
            await throttle.WaitAsync();
            try { await card.LoadCoverAsync(_covers, _catalog.IgdbPlatforms(card.Platform)); } // nunca lanza
            finally { throttle.Release(); }
        }));
    }

    /// <summary>Relee el estado compartido con el servicio (sin tocar la base de datos ni la red).</summary>
    private void RefreshStatuses()
    {
        var statuses = _status.GetAll();
        foreach (var card in _all)
        {
            var s = statuses.GetValueOrDefault(card.Id);
            if (s?.AtUtc != card.Status?.AtUtc || s?.Kind != card.Status?.Kind)
                card.Status = s;
        }
        UpdateSummary();
        WorkerLastSeen = _status.LastHeartbeatUtc;
        IsWorkerAlive = _status.IsWorkerAlive(WorkerAliveWindow);
        if (DateTime.UtcNow - _lastChangesCheck > LocalChangesEvery) _ = RefreshLocalChangesAsync();
    }

    // ---------------------------------------------------------------- Partidas cambiadas

    private static readonly TimeSpan LocalChangesEvery = TimeSpan.FromSeconds(30);
    private DateTime _lastChangesCheck = DateTime.MinValue;
    private bool _checkingChanges;

    /// <summary>
    /// Mira (fuera del hilo de la interfaz) si la fecha o el tamaño de las partidas de cada
    /// juego ha cambiado desde la última sincronización: así se ve qué juegos en modo manual
    /// tienen partidas nuevas por subir.
    /// </summary>
    private async Task RefreshLocalChangesAsync()
    {
        if (_checkingChanges) return;
        _checkingChanges = true;
        _lastChangesCheck = DateTime.UtcNow;
        try
        {
            var cards = _all.ToList();
            var results = await Task.Run(() => cards.Select(c =>
            {
                try { return _sync.HasLocalChanges(c.Game) == true; }
                catch (Exception) { return false; }
            }).ToList());
            for (var i = 0; i < cards.Count; i++)
                cards[i].HasLocalChanges = results[i] && !cards[i].IsSyncing;
            UpdateSummary();
        }
        finally
        {
            _checkingChanges = false;
        }
    }

    // ---------------------------------------------------------------- Emuladores

    public string EmulatorConfigFile => _catalog.UserFile;

    public string EmulatorStatusText => _catalog.UserError is { } error
        ? error
        : _catalog.UserFileExists
            ? L.T($"{_catalog.Emulators.Count} emuladores: los de CloudSave y los de tu archivo.")
            : L.T($"{_catalog.Emulators.Count} emuladores de CloudSave. Crea tu archivo para añadir o cambiar los tuyos.");

    public bool HasEmulatorError => _catalog.UserError != null;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ScanEmulatorsAsync()
    {
        _catalog = EmulatorCatalog.Load(_options.Emulators);
        OnEmulatorCatalogChanged();
        var existing = await _games.GetGamesAsync();
        if (await _dialogs.ShowEmulatorScanAsync(new EmulatorScanViewModel(_games, _covers, _catalog, existing)))
        {
            IsDriveConnected = true; // añadir un juego conecta con Drive
            await RefreshAsync();
            _dialogs.Notify(L.T("Juegos añadidos"), L.T("Ya puedes sincronizar sus partidas."), NotificationType.Success);
        }
    }

    [RelayCommand]
    private void OpenEmulatorConfig()
    {
        try
        {
            EmulatorCatalog.CreateUserTemplate(_catalog.UserFile);
            OpenFile(_catalog.UserFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _dialogs.Notify(L.T("Emuladores"), L.T($"No se ha podido abrir {_catalog.UserFile}: {e.Message}"), NotificationType.Warning);
        }
        OnEmulatorCatalogChanged();
    }

    /// <summary>Abre (en solo lectura, una copia en la caché) la configuración que trae CloudSave, como ejemplo.</summary>
    [RelayCommand]
    private void ShowDefaultEmulatorConfig()
    {
        try
        {
            var file = Path.Combine(AppPaths.CacheDir, "emulators.default.json");
            File.WriteAllText(file, EmulatorCatalog.DefaultsText());
            OpenFile(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _dialogs.Notify(L.T("Emuladores"), e.Message, NotificationType.Warning);
        }
    }

    [RelayCommand]
    private async Task ReloadEmulatorsAsync()
    {
        _options.Reload();
        _catalog = EmulatorCatalog.Load(_options.Emulators);
        OnEmulatorCatalogChanged();
        if (_catalog.UserError is { } error)
            await _dialogs.ShowMessageAsync(L.T("Tu configuración de emuladores tiene un error"),
                error + "\n\n" + L.T("Mientras tanto se usan solo los emuladores de CloudSave."));
        else
            _dialogs.Notify(L.T("Emuladores"), EmulatorStatusText, NotificationType.Success);
    }

    private void OnEmulatorCatalogChanged()
    {
        OnPropertyChanged(nameof(EmulatorConfigFile));
        OnPropertyChanged(nameof(EmulatorStatusText));
        OnPropertyChanged(nameof(HasEmulatorError));
    }

    private static void OpenFile(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await RunAsync(L.T("Actualizando…"), LoadGamesAsync);
        _ = LoadDriveOnlyGamesAsync();
    }

    // ---------------------------------------------------------------- Juegos de otros PCs

    /// <summary>Juegos que están en Google Drive (añadidos en otros PCs) pero no en este.</summary>
    public ObservableCollection<DriveGameViewModel> DriveOnlyGames { get; } = new();
    public bool HasDriveOnlyGames => DriveOnlyGames.Count > 0;
    public string DriveOnlyText => DriveOnlyGames.Count == 1
        ? L.T("Tienes un juego en Google Drive que no está en este PC. Añádelo para descargar sus partidas:")
        : L.T($"Tienes {DriveOnlyGames.Count} juegos en Google Drive que no están en este PC. Añádelos para descargar sus partidas:");

    private int _driveOnlyLoad;

    /// <summary>Consulta Drive en segundo plano; sin conexión simplemente no se muestran.</summary>
    private async Task LoadDriveOnlyGamesAsync()
    {
        var load = ++_driveOnlyLoad;
        IReadOnlyList<DriveGame> list = [];
        if (IsDriveConnected)
        {
            try { list = await _games.GetDriveOnlyGamesAsync(); }
            catch (Exception e) when (GoogleDriveService.IsSessionRejected(e)) { await HandleSessionRejectedAsync(); }
            catch (Exception) { /* sin conexión: no se muestran */ }
        }
        if (load != _driveOnlyLoad) return; // llegó una consulta más nueva
        DriveOnlyGames.Clear();
        foreach (var game in list)
            DriveOnlyGames.Add(new DriveGameViewModel(game, this));
        OnPropertyChanged(nameof(HasDriveOnlyGames));
        OnPropertyChanged(nameof(DriveOnlyText));
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task AddFromDriveAsync(DriveGameViewModel? item)
    {
        if (item == null) return;
        if (!await _dialogs.ShowEditorAsync(new GameEditorViewModel(_games, _dialogs, covers: _covers, fromDrive: item.Game, locations: _locations)))
            return;
        await RefreshAsync();
        // Se descargan ya sus partidas (si aquí también hay, se pregunta cuáles conservar)
        var card = Games.FirstOrDefault(g => string.Equals(g.Name, item.Game.Name, StringComparison.OrdinalIgnoreCase));
        if (card != null)
            await SyncAsync(card);
    }

    // ---------------------------------------------------------------- Juegos

    private bool CanEdit() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task AddAsync()
    {
        if (await _dialogs.ShowEditorAsync(new GameEditorViewModel(_games, _dialogs, covers: _covers, locations: _locations)))
        {
            IsDriveConnected = true; // añadir un juego conecta con Drive
            await RefreshAsync();
            _dialogs.Notify(L.T("Juego añadido"), L.T("Ya puedes sincronizar sus partidas."), NotificationType.Success);
        }
    }

    [RelayCommand]
    private async Task EditAsync(GameCardViewModel? card)
    {
        card ??= SelectedGame;
        if (card == null) return;
        if (!await _dialogs.ShowEditorAsync(new GameEditorViewModel(_games, _dialogs, card, _covers))) return;
        card.Cover = null; // puede haber elegido otra portada: se vuelve a leer
        await RefreshAsync();
    }

    // ---------------------------------------------------------------- Google Drive

    private bool CanConnect() => !IsBusy && !IsDriveConnected;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private Task ConnectDriveAsync() => RunAsync(L.T("Conectando con Google Drive (revisa el navegador)…"), SignInAsync);

    /// <summary>
    /// Abre el navegador para elegir cuenta. Si es otra distinta de aquella en la que están
    /// las carpetas de los juegos, pregunta antes de enlazarlos con la nueva.
    /// </summary>
    private async Task SignInAsync()
    {
        try
        {
            await SignInCoreAsync();
        }
        finally
        {
            LoginUrl = null;
        }
    }

    /// <summary>Dirección de inicio de sesión de Google mientras se espera al navegador.</summary>
    [ObservableProperty]
    private string? _loginUrl;

    [RelayCommand]
    private void OpenLoginUrl()
    {
        if (LoginUrl == null) return;
        try
        {
            Process.Start(new ProcessStartInfo(LoginUrl) { UseShellExecute = true });
        }
        catch (Exception)
        {
            _dialogs.Notify(L.T("No se pudo abrir el navegador"), L.T("Usa «Copiar enlace» y pégalo en tu navegador."),
                NotificationType.Warning);
        }
    }

    [RelayCommand]
    private async Task CopyLoginUrlAsync()
    {
        if (LoginUrl == null) return;
        await _dialogs.CopyToClipboardAsync(LoginUrl);
        _dialogs.Notify(L.T("Enlace copiado"), L.T("Pégalo en tu navegador para iniciar sesión."), NotificationType.Success);
    }

    private async Task SignInCoreAsync()
    {
        SignInCheck check;
        // Si el usuario cierra el navegador sin aceptar, no se queda esperando para siempre
        using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
        {
            try
            {
                check = await _games.SignInAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                throw new CloudSaveException(L.T("No se completó el inicio de sesión en el navegador. Vuelve a pulsar «Conectar»."));
            }
            catch (Google.Apis.Auth.OAuth2.Responses.TokenResponseException e)
            {
                throw new CloudSaveException(e.Error?.Error == "access_denied"
                    ? L.T("No se dio permiso a CloudSave en Google. Vuelve a pulsar «Conectar» y acepta el permiso.")
                    : L.T($"Google rechazó el inicio de sesión: {e.Error?.ErrorDescription ?? e.Message}"));
            }
        }

        if (check.IsOtherAccount)
        {
            var previous = check.PreviousAccount!.Email;
            var current = check.Account.Email;
            var message = check.GameCount == 1
                ? L.T($"Tu juego tiene las partidas en la cuenta {previous}, pero has entrado con {current}.")
                : L.T($"Tus {check.GameCount} juegos tienen las partidas en la cuenta {previous}, pero has entrado con {current}.");
            var choice = await _dialogs.ChooseAsync(L.T("Otra cuenta de Google"),
                message + "\n\n" +
                L.T("Si sigues, las partidas se guardarán a partir de ahora en la nueva cuenta (las de la otra no se borran). Si en la nueva ya había partidas de CloudSave con el mismo nombre de juego, se te preguntará cuáles conservar al sincronizar."),
                L.T("Cancelar"), L.T($"Usar {current}"));
            if (choice != 1)
            {
                await _games.DisconnectAsync();
                return;
            }
        }

        await _games.CompleteSignInAsync(check.Account, check.IsOtherAccount);
        Account = check.Account;
        IsDriveConnected = true;
        IsSessionExpired = false;
        _dialogs.Notify("Google Drive", L.T($"Conectado como {check.Account.Email}."), NotificationType.Success);
        if (check.IsOtherAccount)
            await LoadGamesAsync();
        _ = LoadDriveOnlyGamesAsync();
    }

    private bool CanDisconnect() => !IsBusy && IsDriveConnected;

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private async Task DisconnectDriveAsync()
    {
        if (!await _dialogs.ConfirmAsync(L.T("Cerrar sesión de Google Drive"),
                L.T("El servicio en segundo plano también dejará de sincronizar hasta que vuelvas a conectar.")))
            return;
        await RunAsync(L.T("Cerrando sesión…"), async () =>
        {
            await _games.DisconnectAsync();
            IsDriveConnected = false;
            _dialogs.Notify("Google Drive", L.T("Sesión cerrada."));
        });
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private async Task SwitchAccountAsync()
    {
        var current = Account?.Email is { Length: > 0 } email ? $" ({email})" : "";
        if (!await _dialogs.ConfirmAsync(L.T("Cambiar de cuenta"),
                L.T($"Se cerrará la sesión actual{current} y se abrirá el navegador para que elijas otra cuenta de Google.")))
            return;
        await RunAsync(L.T("Cambiando de cuenta (revisa el navegador)…"), async () =>
        {
            await _games.DisconnectAsync();
            IsDriveConnected = false;
            await SignInAsync();
        });
    }

    // ---------------------------------------------------------------- Cuenta y claves

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccountText), nameof(HasAccount))]
    private DriveAccount? _account;

    public bool HasAccount => IsDriveConnected && Account is { Email.Length: > 0 };
    public string AccountText => Account is { } a
        ? (a.DisplayName.Length > 0 ? $"{a.DisplayName} · {a.Email}" : a.Email)
        : "";

    partial void OnIsDriveConnectedChanged(bool value)
    {
        OnPropertyChanged(nameof(HasAccount));
        if (!value) _ = LoadDriveOnlyGamesAsync(); // sin sesión: se vacía la lista
    }

    /// <summary>
    /// Bases de datos de versiones anteriores no saben con qué cuenta se crearon: se
    /// pregunta a Google en segundo plano, sin molestar si no hay conexión.
    /// </summary>
    /// <summary>Google rechazó la sesión guardada: hay que volver a conectar.</summary>
    [ObservableProperty]
    private bool _isSessionExpired;

    /// <summary>
    /// La sesión de Google ya no sirve (caducó o se retiró el permiso): se olvida, para que
    /// «Volver a conectar» abra el navegador, y se avisa con una banda en vez de un error.
    /// </summary>
    private async Task HandleSessionRejectedAsync()
    {
        try { await _games.Drive.ForgetRejectedSessionAsync(); }
        catch (IOException) { /* se reintentará al conectar */ }
        IsDriveConnected = false;
        IsSessionExpired = true;
    }

    private async Task LoadAccountAsync()
    {
        Account = _games.KnownAccount;
        if (!IsDriveConnected || Account != null) return;
        try
        {
            Account = await _games.RememberCurrentAccountAsync();
        }
        catch (Exception e) when (GoogleDriveService.IsSessionRejected(e))
        {
            await HandleSessionRejectedAsync();
        }
        catch
        {
            // Sin conexión: se verá al sincronizar
        }
    }

    public string GoogleKeysText => DescribeKeys(_options.Google.Source,
        L.T("Sin claves: no se puede sincronizar"));
    public string IgdbKeysText => DescribeKeys(_options.Igdb.Source,
        L.T("Sin claves: no se descargarán portadas"));

    private static string DescribeKeys(KeySource source, string none) => source switch
    {
        KeySource.Bundled => L.T("Las que vienen con CloudSave"),
        KeySource.User => L.T("Las tuyas"),
        KeySource.Environment => L.T("Variables de entorno CLOUDSAVE_…"),
        _ => none,
    };

    [RelayCommand]
    private async Task EditKeysAsync()
    {
        KeysEditorViewModel editor;
        try
        {
            editor = new KeysEditorViewModel(_options.Google, _options.Igdb);
        }
        catch (InvalidDataException e)
        {
            await _dialogs.ShowMessageAsync(L.T("No se puede leer la configuración"), e.Message);
            return;
        }
        if (!await _dialogs.ShowKeysEditorAsync(editor))
            return;

        _options.Reload();
        OnPropertyChanged(nameof(GoogleKeysText));
        OnPropertyChanged(nameof(IgdbKeysText));
        OnPropertyChanged(nameof(IsGoogleConfigured));
        OnPropertyChanged(nameof(ShowSetupBanner));

        // La sesión de Google pertenece a las claves anteriores: hay que volver a entrar
        if (editor.GoogleChanged && IsDriveConnected)
        {
            await RunAsync(L.T("Cerrando la sesión anterior…"), async () =>
            {
                await _games.DisconnectAsync();
                IsDriveConnected = false;
            });
            _dialogs.Notify(L.T("Claves de Google cambiadas"), L.T("Vuelve a pulsar «Conectar Drive» para entrar con las nuevas."),
                NotificationType.Warning);
        }
        else
        {
            _dialogs.Notify(L.T("Claves guardadas"), L.T("CloudSave ya usa las nuevas claves."), NotificationType.Success);
        }

        if (editor.IgdbChanged)
            foreach (var card in _all.Where(c => c.Cover == null))
                _ = card.LoadCoverAsync(_covers, _catalog.IgdbPlatforms(card.Platform));

        RestartWorker();
    }

    /// <summary>El servicio lee las claves al arrancar: si está en marcha se reinicia.</summary>
    private async void RestartWorker()
    {
        if (!IsWorkerAlive) return;
        try
        {
            await _background.RestartAsync();
        }
        catch (Exception)
        {
            _dialogs.Notify(L.T("Servicio en segundo plano"),
                L.T("No se pudo reiniciar: desactívalo y actívalo en Ajustes para que use las nuevas claves."),
                NotificationType.Warning);
        }
    }

    // ---------------------------------------------------------------- Segundo plano

    public bool IsBackgroundSupported => _background.IsSupported;
    public string WorkerLogHint => _background.LogHint;

    private bool _isBackgroundEnabled;
    private bool _changingBackground;

    /// <summary>Interruptor «Sincronizar en segundo plano».</summary>
    public bool IsBackgroundEnabled
    {
        get => _isBackgroundEnabled;
        set
        {
            if (value == _isBackgroundEnabled || _changingBackground) return;
            _ = SetBackgroundAsync(value);
        }
    }

    private async Task SetBackgroundAsync(bool enable)
    {
        _changingBackground = true;
        SetProperty(ref _isBackgroundEnabled, enable, nameof(IsBackgroundEnabled));
        OnPropertyChanged(nameof(WorkerStatusText));
        try
        {
            if (enable) await _background.EnableAsync();
            else await _background.DisableAsync();
            _dialogs.Notify(L.T("Segundo plano"), enable
                ? L.T("CloudSave sincronizará tus partidas aunque cierres esta ventana, también al iniciar sesión.")
                : L.T("Desactivado: solo se sincroniza con CloudSave abierto."), NotificationType.Success);
        }
        catch (Exception e)
        {
            await _dialogs.ShowMessageAsync(enable ? L.T("No se pudo activar") : L.T("No se pudo desactivar"), e.Message);
        }
        finally
        {
            _changingBackground = false;
            SetProperty(ref _isBackgroundEnabled, _background.IsEnabled, nameof(IsBackgroundEnabled));
            OnPropertyChanged(nameof(WorkerStatusText));
            // El servicio tarda unos segundos en dar señales de vida
            await Task.Delay(TimeSpan.FromSeconds(3));
            RefreshStatuses();
        }
    }

    // ---------------------------------------------------------------- Sincronización

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task SyncAllAsync()
    {
        var uploaded = 0; var downloaded = 0; var skipped = 0;
        var errors = new List<string>();
        await RunAsync(L.T("Sincronizando…"), async () =>
        {
            foreach (var card in _all.ToList())
            {
                BusyText = L.T($"Sincronizando {card.Name}…");
                card.IsSyncing = true;
                try
                {
                    var report = await _sync.SyncAsync(card.Id, ResolveConflictAsync);
                    switch (report.Outcome)
                    {
                        case SyncOutcome.Uploaded: uploaded++; break;
                        case SyncOutcome.Downloaded: downloaded++; break;
                        case SyncOutcome.Skipped: skipped++; break;
                    }
                }
                catch (Exception e) when (!GoogleDriveService.IsSessionRejected(e))
                {
                    errors.Add($"• {card.Name}: {e.Message}"); // un juego con error no detiene los demás
                }
                finally
                {
                    card.IsSyncing = false;
                }
            }
            IsDriveConnected = true;
            await LoadGamesAsync();
        });

        var summary = uploaded + downloaded == 0 && skipped == 0 && errors.Count == 0
            ? L.T("Todo estaba al día.")
            : L.T($"{uploaded} subido(s), {downloaded} descargado(s)") + (skipped > 0 ? L.T($", {skipped} conflicto(s) pendiente(s)") : "");
        if (errors.Count == 0)
            _dialogs.Notify(L.T("Sincronización terminada"), summary, skipped > 0 ? NotificationType.Warning : NotificationType.Success);
        else
            await _dialogs.ShowMessageAsync(L.T("Sincronización con errores"), summary + "\n\n" + string.Join("\n", errors));
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task SyncAsync(GameCardViewModel? card) =>
        RunSyncAsync(card, L.T("Sincronizando…"), id => _sync.SyncAsync(id, ResolveConflictAsync));

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task ForceUploadAsync(GameCardViewModel? card) =>
        RunSyncAsync(card, L.T("Subiendo partidas…"), id => _sync.ForceUploadAsync(id));

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ForceDownloadAsync(GameCardViewModel? card)
    {
        card ??= SelectedGame;
        if (card == null) return;
        if (!await _dialogs.ConfirmAsync(L.T("Restaurar desde la nube"),
                L.T($"¿Sustituir las partidas de «{card.Name}» en este equipo por la última copia de la nube?") + "\n\n" +
                L.T("Antes se guarda una copia de las actuales.")))
            return;
        await RunSyncAsync(card, L.T("Descargando partidas…"), id => _sync.ForceDownloadAsync(id));
    }

    private async Task RunSyncAsync(GameCardViewModel? card, string message, Func<long, Task<SyncReport>> action)
    {
        card ??= SelectedGame;
        if (card == null) return;
        card.IsSyncing = true;
        try
        {
            await RunAsync($"{card.Name}: {message}", async () =>
            {
                var report = await action(card.Id);
                IsDriveConnected = true;
                await LoadGamesAsync();
                var type = report.Outcome == SyncOutcome.Skipped ? NotificationType.Warning : NotificationType.Success;
                _dialogs.Notify(report.GameName, report.Message, type);
            });
        }
        finally
        {
            card.IsSyncing = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ShowVersionsAsync(GameCardViewModel? card)
    {
        card ??= SelectedGame;
        if (card == null) return;
        IReadOnlyList<RemoteBackup>? versions = null;
        await RunAsync(L.T($"{card.Name}: buscando copias en la nube…"), async () => versions = await _sync.ListVersionsAsync(card.Id));
        if (versions == null) return; // error (ya mostrado)
        if (versions.Count == 0)
        {
            await _dialogs.ShowMessageAsync(L.T("Versiones anteriores"), L.T($"Todavía no hay copias de «{card.Name}» en la nube."));
            return;
        }

        var chosen = await _dialogs.ShowVersionsAsync(new VersionsViewModel(card.Name, versions));
        if (chosen == null) return;
        if (!await _dialogs.ConfirmAsync(L.T("Restaurar versión"),
                L.T($"¿Sustituir las partidas de «{card.Name}» en este PC por la copia de {chosen.WhenText.ToLowerInvariant()}?") + "\n\n" +
                L.T("Antes se guarda una copia de las actuales.") +
                (chosen.IsLatest ? "" : L.T(" La elegida se subirá como la más reciente, para que tus otros PCs también la usen."))))
            return;
        await RunSyncAsync(card, L.T("Restaurando la versión…"), id => _sync.RestoreVersionAsync(id, chosen.Backup.Id));
    }

    private async Task<ConflictChoice> ResolveConflictAsync(SyncConflict conflict)
    {
        var remote = conflict.Remote;
        var when = remote.CreatedUtc == DateTime.MinValue ? "" : $" {GameCardViewModel.Relative(remote.CreatedUtc.ToLocalTime())}";
        var from = string.IsNullOrEmpty(remote.Machine) ? "" : L.T($" desde {remote.Machine}");
        var why = conflict.HasHistory
            ? L.T("Las partidas han cambiado en este equipo y también en la nube.")
            : L.T("Es la primera sincronización en este equipo y las partidas no coinciden con las de la nube.");

        var choice = await _dialogs.ChooseAsync(L.T($"Conflicto en «{conflict.GameName}»"),
            why + "\n\n" + L.T($"En la nube: subidas{from}{when}.") + "\n" + L.T($"En este equipo: {conflict.LocalPath}") + "\n\n" +
            L.T("La versión que no elijas no se pierde: queda como copia anterior en la nube o como copia de seguridad local."),
            L.T("Ahora no"), L.T("Usar la de la nube"), L.T("Subir la de este equipo"));

        return choice switch
        {
            1 => ConflictChoice.DownloadRemote,
            2 => ConflictChoice.UploadLocal,
            _ => ConflictChoice.Skip,
        };
    }

    // ---------------------------------------------------------------- Carpetas y datos

    [RelayCommand]
    private void OpenSaveFolder(GameCardViewModel? card)
    {
        card ??= SelectedGame;
        if (card?.PathSave is not { } path) return;
        path = SaveSyncService.ExpandPath(path);
        if (Directory.Exists(path))
            OpenFolder(path);
        else
            _dialogs.Notify(card.Name, L.T($"La carpeta no existe en este equipo:\n{path}"), NotificationType.Warning);
    }

    [RelayCommand]
    private void OpenConfigFolder() => OpenFolder(AppPaths.ConfigDir);

    [RelayCommand]
    private void OpenBackupsFolder()
    {
        Directory.CreateDirectory(BackupsFolder);
        OpenFolder(BackupsFolder);
    }

    // En Linux UseShellExecute usa xdg-open; en Windows, el Explorador
    private static void OpenFolder(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ResetAllAsync()
    {
        if (await _dialogs.ChooseAsync(L.T("¿Vaciar la lista de juegos?"),
                L.T("CloudSave olvidará los juegos que has añadido en este PC y sus portadas. Los juegos seguirán instalados y sus partidas no se tocan.\n\nTendrás que volver a añadirlos para sincronizarlos."),
                L.T("Cancelar"), L.T("Vaciar la lista")) != 1)
            return;
        // Conservar es la opción principal (Intro); cerrar o Escape cancela todo
        var choice = await _dialogs.ChooseAsync(L.T("¿Qué hago con las copias de Google Drive?"),
            L.T("Puedes conservar en Google Drive las copias de tus partidas o borrarlas también. Si las borras, se eliminan para siempre y tus otros PCs dejarán de tenerlas."),
            L.T("Cancelar"), L.T("Borrar copias"), L.T("Conservar copias"));
        if (choice is not (1 or 2)) return;
        var alsoDrive = choice == 1;

        await RunAsync(L.T("Vaciando la lista…"), async () =>
        {
            await _games.ResetAllAsync(alsoDrive);
            _status.Clear();
            await LoadGamesAsync();
            _dialogs.Notify(L.T("Lista vaciada"), alsoDrive ? L.T("También se han borrado las copias de Google Drive.") : L.T("Las copias de Google Drive se conservan."));
        });
    }

    private async Task RunAsync(string message, Func<Task> action)
    {
        IsBusy = true;
        BusyText = message;
        try
        {
            await action();
        }
        catch (SyncBusyException)
        {
            _dialogs.Notify(L.T("Un momento"), L.T("El servicio en segundo plano está sincronizando. Inténtalo en unos segundos."),
                NotificationType.Warning);
        }
        catch (Exception e) when (GoogleDriveService.IsSessionRejected(e) && IsDriveConnected)
        {
            await HandleSessionRejectedAsync();
        }
        catch (CloudSaveException e)
        {
            await _dialogs.ShowMessageAsync(L.T("No se ha podido completar"), e.Message);
        }
        catch (Exception e)
        {
            await _dialogs.ShowMessageAsync(L.T("Error"), e.ToString());
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
            RefreshStatuses();
        }
    }
}
