using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using CloudSave.Desktop.ViewModels;
using CloudSave.Desktop.Views;
using CloudSave.Core.Localization;

namespace CloudSave.Desktop.Services;

/// <summary>Diálogos que los ViewModels pueden pedir sin conocer las ventanas.</summary>
public interface IDialogService
{
    Task<bool> ShowEditorAsync(GameEditorViewModel editor);
    /// <summary>Ventana «Usar mis propias claves»; true si se guardaron cambios.</summary>
    Task<bool> ShowKeysEditorAsync(KeysEditorViewModel editor);
    /// <summary>Ventana «Versiones anteriores»; devuelve la copia elegida o null.</summary>
    Task<VersionItem?> ShowVersionsAsync(VersionsViewModel versions);
    /// <summary>Ventana «Juegos de emuladores»; true si se añadió algún juego.</summary>
    Task<bool> ShowEmulatorScanAsync(EmulatorScanViewModel scan);
    /// <summary>Añadir o cambiar un juego del backlog; devuelve el juego o null si se cancela.</summary>
    Task<CloudSave.Core.Backlog.BacklogItem?> ShowBacklogEditorAsync(BacklogItemEditorViewModel editor);
    Task<bool> ConfirmAsync(string title, string message);
    Task ShowMessageAsync(string title, string message);
    /// <summary>Muestra varias opciones; devuelve el índice elegido o -1 si se cierra.</summary>
    Task<int> ChooseAsync(string title, string message, params string[] options);
    Task<string?> PickFolderAsync(string title, string? startPath = null);
    Task CopyToClipboardAsync(string text);
    /// <summary>Aviso flotante que desaparece solo (no interrumpe como un diálogo).</summary>
    void Notify(string title, string message, NotificationType type = NotificationType.Information);
}

public sealed class DialogService : IDialogService
{
    private readonly Window owner;
    private WindowNotificationManager? _notifications;

    public DialogService(Window owner)
    {
        this.owner = owner;
        // El gestor de avisos se crea al abrir la ventana: si se crea con el primer aviso,
        // aún no tiene la plantilla aplicada y ese aviso se pierde.
        owner.Opened += (_, _) => GetNotificationManager();
    }

    private WindowNotificationManager GetNotificationManager() =>
        _notifications ??= new WindowNotificationManager(owner)
        {
            Position = NotificationPosition.BottomRight,
            MaxItems = 3,
            Margin = new Avalonia.Thickness(0, 0, 8, 8),
        };

    public void Notify(string title, string message, NotificationType type = NotificationType.Information)
    {
        var duration = type == NotificationType.Error ? TimeSpan.FromSeconds(10) : TimeSpan.FromSeconds(4);
        var notification = new Notification(title, message, type, duration);
        var manager = GetNotificationManager();
        if (manager.IsLoaded)
        {
            manager.Show(notification);
            return;
        }
        void ShowWhenLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            manager.Loaded -= ShowWhenLoaded;
            manager.Show(notification);
        }
        manager.Loaded += ShowWhenLoaded;
    }

    public async Task<bool> ShowEditorAsync(GameEditorViewModel editor)
    {
        var window = new GameEditorWindow { DataContext = editor };
        editor.CloseRequested += saved => window.Close(saved);
        return await window.ShowDialog<bool>(owner);
    }

    public async Task<VersionItem?> ShowVersionsAsync(VersionsViewModel versions)
    {
        var window = new VersionsWindow { DataContext = versions };
        versions.CloseRequested += chosen => window.Close(chosen);
        return await window.ShowDialog<VersionItem?>(owner);
    }

    public async Task<bool> ShowEmulatorScanAsync(EmulatorScanViewModel scan)
    {
        var window = new EmulatorScanWindow { DataContext = scan };
        scan.CloseRequested += added => window.Close(added);
        window.Opened += async (_, _) => await scan.ScanAsync();
        return await window.ShowDialog<bool>(owner);
    }

    public async Task<CloudSave.Core.Backlog.BacklogItem?> ShowBacklogEditorAsync(BacklogItemEditorViewModel editor)
    {
        var window = new BacklogItemWindow { DataContext = editor };
        editor.CloseRequested += item => window.Close(item);
        return await window.ShowDialog<CloudSave.Core.Backlog.BacklogItem?>(owner);
    }

    public async Task<bool> ShowKeysEditorAsync(KeysEditorViewModel editor)
    {
        var window = new KeysWindow { DataContext = editor };
        editor.CloseRequested += saved => window.Close(saved);
        return await window.ShowDialog<bool>(owner);
    }

    public async Task<bool> ConfirmAsync(string title, string message) =>
        await ChooseAsync(title, message, L.T("No"), L.T("Sí")) == 1;

    public Task ShowMessageAsync(string title, string message) => ChooseAsync(title, message, L.T("Aceptar"));

    public async Task<string?> PickFolderAsync(string title, string? startPath = null)
    {
        // Busca la ventana activa para que el selector salga encima del editor
        var top = TopLevel.GetTopLevel(ActiveWindow()) ?? owner;

        IStorageFolder? start = null;
        if (!string.IsNullOrWhiteSpace(startPath) && Directory.Exists(startPath))
            start = await top.StorageProvider.TryGetFolderFromPathAsync(startPath);

        var result = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        return result.Count > 0 ? result[0].TryGetLocalPath() : null;
    }

    public async Task CopyToClipboardAsync(string text)
    {
        if (TopLevel.GetTopLevel(owner)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
    }

    private Window ActiveWindow() =>
        // Solo las visibles: la pregunta que se acaba de cerrar puede seguir un momento en la lista
        owner.OwnedWindows.LastOrDefault(w => w.IsVisible && w.IsActive)
        ?? owner.OwnedWindows.LastOrDefault(w => w.IsVisible) ?? owner;

    public async Task<int> ChooseAsync(string title, string message, params string[] options)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        for (var i = 0; i < options.Length; i++)
        {
            var index = i;
            var button = new Button
            {
                Content = options[i],
                MinWidth = 80,
                IsDefault = i == options.Length - 1, // la última opción es la principal
                IsCancel = i == 0 && options.Length > 1, // la primera es "cancelar" (tecla Escape)
            };
            if (button.IsDefault) button.Classes.Add("accent");
            button.Click += (_, _) => dialog.Close(index);
            buttons.Children.Add(button);
        }

        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(24, 20),
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = title, FontSize = 18, FontWeight = Avalonia.Media.FontWeight.SemiBold,
                                TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new SelectableTextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, LineHeight = 20 },
                new Border { Height = 4 },
                buttons,
            },
        };

        // Cerrar con la X o Escape devuelve -1
        return await dialog.ShowDialog<int?>(ActiveWindow()) ?? -1;
    }
}
