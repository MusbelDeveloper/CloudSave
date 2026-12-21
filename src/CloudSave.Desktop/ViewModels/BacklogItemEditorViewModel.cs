using System.Collections.ObjectModel;
using System.Globalization;
using CloudSave.Core.Backlog;
using CloudSave.Core.Emulators;
using CloudSave.Core.Localization;
using CloudSave.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CloudSave.Desktop.ViewModels;

public sealed record PlatformOption(string? Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Añadir o cambiar un juego del backlog.</summary>
public partial class BacklogItemEditorViewModel : ObservableObject
{
    private readonly CoverService _covers;
    private readonly EmulatorCatalog _catalog;
    private readonly RetroAchievementsClient _ra;
    private readonly BacklogItem? _existing;

    /// <summary>Se dispara para cerrar la ventana con el juego (o null si se cancela).</summary>
    public event Action<BacklogItem?>? CloseRequested;

    public BacklogItemEditorViewModel(CoverService covers, EmulatorCatalog catalog, RetroAchievementsClient ra, BacklogItem? existing)
    {
        _covers = covers;
        _catalog = catalog;
        _ra = ra;
        _existing = existing;
        SearchGames = SearchGamesAsync;

        Platforms = new[] { new PlatformOption(null, L.T("PC / otra")) }
            .Concat(catalog.Platforms.Select(p => new PlatformOption(p.Key, p.Value.Name)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
            .ToList();

        if (existing != null)
        {
            _name = existing.Name;
            _serial = existing.Serial ?? "";
            _retroId = existing.RetroAchievementsId?.ToString(CultureInfo.InvariantCulture) ?? "";
            _targetHours = existing.TargetHours?.ToString("0.#", CultureInfo.CurrentCulture) ?? "";
        }
        _selectedPlatform = Platforms.FirstOrDefault(p => p.Id == existing?.Platform) ?? Platforms[0];
    }

    public bool IsNew => _existing == null;
    public string Title => IsNew ? L.T("Añadir al backlog · CloudSave") : L.T("Editar · CloudSave");
    public string Heading => IsNew ? L.T("Añadir al backlog") : L.T($"Editar «{_existing!.Name}»");

    public IReadOnlyList<PlatformOption> Platforms { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _name = "";

    [ObservableProperty]
    private PlatformOption _selectedPlatform;

    [ObservableProperty]
    private string _serial = "";

    [ObservableProperty]
    private string _retroId = "";

    [ObservableProperty]
    private string _targetHours = "";

    [ObservableProperty]
    private string? _error;

    // ---------------------------------------------------------------- Sugerencias de IGDB

    public Func<string?, CancellationToken, Task<IEnumerable<object>>> SearchGames { get; }

    private async Task<IEnumerable<object>> SearchGamesAsync(string? text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var results = (await _covers.SearchAsync(text, ct)).Select(s => new GameSuggestionViewModel(s)).ToList();
        foreach (var r in results) _ = r.LoadThumbAsync(ct);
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

    private GameSuggestion? _chosen;

    /// <summary>Portada de la sugerencia elegida, o null si no se eligió ninguna o se cambió el nombre después.</summary>
    public string? ChosenImageId => _chosen != null && _chosen.Name == Name.Trim() ? _chosen.ImageId : null;

    // ---------------------------------------------------------------- RetroAchievements

    public bool HasRetroAchievements => _ra.IsConfigured;
    public bool CanSearchRetro => _ra.IsConfigured && (_catalog.Platform(SelectedPlatform.Id)?.RetroAchievements ?? 0) > 0;

    partial void OnSelectedPlatformChanged(PlatformOption value) => OnPropertyChanged(nameof(CanSearchRetro));

    public ObservableCollection<RetroGame> RetroResults { get; } = new();
    public bool HasRetroResults => RetroResults.Count > 0;

    [ObservableProperty]
    private RetroGame? _selectedRetro;

    partial void OnSelectedRetroChanged(RetroGame? value)
    {
        if (value != null) RetroId = value.Id.ToString(CultureInfo.InvariantCulture);
    }

    [ObservableProperty]
    private string? _retroStatus;

    [RelayCommand]
    private async Task SearchRetroAsync()
    {
        RetroResults.Clear();
        OnPropertyChanged(nameof(HasRetroResults));
        var console = _catalog.Platform(SelectedPlatform.Id)?.RetroAchievements ?? 0;
        if (console == 0 || string.IsNullOrWhiteSpace(Name)) return;
        RetroStatus = L.T("Buscando en RetroAchievements…");
        try
        {
            var found = await _ra.SearchAsync(console, Name);
            foreach (var g in found) RetroResults.Add(g);
            OnPropertyChanged(nameof(HasRetroResults));
            RetroStatus = found.Count == 0 ? L.T("No hay ningún juego con ese nombre y logros en esa consola.") : null;
        }
        catch (CloudSaveException e)
        {
            RetroStatus = e.Message;
        }
    }

    // ---------------------------------------------------------------- Guardar

    private bool CanSave() => !string.IsNullOrWhiteSpace(Name);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        Error = null;
        int? retro = null;
        if (RetroId.Trim().Length > 0)
        {
            if (!int.TryParse(RetroId.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            {
                Error = L.T("El número de RetroAchievements tiene que ser el número de la página del juego (p. ej. 2672).");
                return;
            }
            retro = id;
        }
        double? target = null;
        if (TargetHours.Trim().Length > 0)
        {
            var text = TargetHours.Trim().Replace(',', '.');
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var h) || h <= 0 || h >= 100_000)
            {
                Error = L.T("Las horas tienen que ser un número positivo (p. ej. 55 o 42,5).");
                return;
            }
            target = h;
        }

        var item = new BacklogItem
        {
            Id = _existing?.Id ?? Guid.NewGuid().ToString("N"),
            Name = Name.Trim(),
            Platform = SelectedPlatform.Id,
            Serial = Serial.Trim().Length == 0 ? null : Serial.Trim().ToUpperInvariant(),
            RetroAchievementsId = retro,
            TargetHours = target,
            IgdbHours = _existing?.IgdbHours,
        };
        CloseRequested?.Invoke(item);
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);
}
