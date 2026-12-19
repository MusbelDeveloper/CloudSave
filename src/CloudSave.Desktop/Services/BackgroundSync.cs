using System.Diagnostics;
using System.Runtime.Versioning;
using CloudSave.Core.Services;
using CloudSave.Worker;
using CloudSave.Core.Localization;

namespace CloudSave.Desktop.Services;

/// <summary>
/// Activa o desactiva el servicio en segundo plano («CloudSave --worker») para que
/// arranque solo al iniciar sesión:
///  - Linux con systemd: servicio de usuario (~/.config/systemd/user/cloudsave.service)
///  - Linux sin systemd: autoarranque del escritorio (~/.config/autostart)
///  - Windows: clave Run del usuario (sin permisos de administrador)
///  - macOS: agente de launchd del usuario (~/Library/LaunchAgents)
/// </summary>
public abstract class BackgroundSync
{
    public static BackgroundSync Create()
    {
        if (OperatingSystem.IsWindows()) return new WindowsBackgroundSync();
        if (OperatingSystem.IsLinux())
            return SystemdBackgroundSync.IsAvailable ? new SystemdBackgroundSync() : new XdgBackgroundSync();
        if (OperatingSystem.IsMacOS()) return new LaunchdBackgroundSync();
        return new UnsupportedBackgroundSync();
    }

    public virtual bool IsSupported => true;
    public abstract bool IsEnabled { get; }
    /// <summary>Dónde ver lo que hace el servicio.</summary>
    public abstract string LogHint { get; }

    public abstract Task EnableAsync();
    public abstract Task DisableAsync();
    /// <summary>Lo reinicia si está en marcha (p. ej. tras cambiar las claves).</summary>
    public abstract Task RestartAsync();
    /// <summary>
    /// Al abrir la interfaz: si el programa se movió o se actualizó (otra AppImage, otra
    /// carpeta), corrige la ruta guardada para que el servicio siga arrancando.
    /// </summary>
    public abstract Task RefreshAsync();

    // ---------------------------------------------------------------- Cómo lanzarlo

    /// <summary>Programa y argumentos para lanzar el servicio desde fuera.</summary>
    protected static (string File, string[] Args, string? DotnetRoot) WorkerCommand()
    {
        // Dentro de una AppImage, el ejecutable real está en un montaje temporal: hay que
        // lanzar la propia AppImage
        var appImage = Environment.GetEnvironmentVariable("APPIMAGE");
        if (!string.IsNullOrEmpty(appImage) && File.Exists(appImage))
            return (appImage, new[] { "--worker" }, null);

        var exe = Environment.ProcessPath ?? throw new CloudSaveException(L.T("No se encuentra el ejecutable de CloudSave."));
        var dotnetRoot = FrameworkDependentRoot();
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            // Arrancado con «dotnet CloudSave.dll» (desarrollo)
            var dll = Path.Combine(AppContext.BaseDirectory, "CloudSave.dll");
            return (exe, new[] { dll, "--worker" }, dotnetRoot);
        }
        return (exe, new[] { "--worker" }, dotnetRoot);
    }

    /// <summary>
    /// Carpeta de .NET si el programa no lo lleva incluido (compilación de desarrollo);
    /// el servicio la necesita si .NET no está instalado en el sitio estándar (~/.dotnet).
    /// </summary>
    private static string? FrameworkDependentRoot()
    {
        var coreLibDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
        if (string.IsNullOrEmpty(coreLibDir)) return null;
        if (Path.GetFullPath(coreLibDir).TrimEnd(Path.DirectorySeparatorChar) ==
            Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar))
            return null; // .NET incluido en el programa
        // <root>/shared/Microsoft.NETCore.App/<versión>/System.Private.CoreLib.dll
        return Directory.GetParent(coreLibDir)?.Parent?.Parent?.FullName;
    }

    protected static void StartDetached()
    {
        var (file, args, dotnetRoot) = WorkerCommand();
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (dotnetRoot != null) psi.Environment["DOTNET_ROOT"] = dotnetRoot;
        using var _ = Process.Start(psi);
    }

    protected static async Task<string> RunAsync(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new CloudSaveException(L.T($"No se pudo ejecutar {file}."));
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0)
        {
            var error = (await stderr).Trim();
            throw new CloudSaveException(L.T($"{file} {string.Join(' ', args)} falló:\n{error}"));
        }
        return await stdout;
    }
}

/// <summary>Linux con systemd: servicio de usuario.</summary>
public sealed class SystemdBackgroundSync : BackgroundSync
{
    private const string Unit = "cloudsave.service";

    public static bool IsAvailable =>
        Directory.Exists("/run/systemd/system") &&
        (File.Exists("/usr/bin/systemctl") || File.Exists("/bin/systemctl"));

    private static string UnitFile => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "systemd", "user", Unit);

    public override bool IsEnabled => File.Exists(UnitFile);
    public override string LogHint => "journalctl --user -u cloudsave -f";

    private static string CurrentUnit()
    {
        var (file, args, root) = WorkerCommand();
        return SystemdUnit.Build(file, args, root);
    }

    public override async Task EnableAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(UnitFile)!);
        await File.WriteAllTextAsync(UnitFile, CurrentUnit());
        await RunAsync("systemctl", "--user", "daemon-reload");
        // Si había uno arrancado a mano, lo sustituye el de systemd
        WorkerHost.Stop();
        await RunAsync("systemctl", "--user", "enable", "--now", Unit);
    }

    public override async Task DisableAsync()
    {
        if (!File.Exists(UnitFile)) return;
        try { await RunAsync("systemctl", "--user", "disable", "--now", Unit); }
        finally
        {
            File.Delete(UnitFile);
            await RunAsync("systemctl", "--user", "daemon-reload");
        }
    }

    public override Task RestartAsync() =>
        IsEnabled ? RunAsync("systemctl", "--user", "try-restart", Unit) : Task.CompletedTask;

    public override async Task RefreshAsync()
    {
        if (!IsEnabled) return;
        var wanted = CurrentUnit();
        if (await File.ReadAllTextAsync(UnitFile) == wanted) return;
        await File.WriteAllTextAsync(UnitFile, wanted);
        await RunAsync("systemctl", "--user", "daemon-reload");
        await RunAsync("systemctl", "--user", "restart", Unit);
    }
}

/// <summary>Arranque al iniciar sesión sin un gestor de servicios: se lanza el proceso directamente.</summary>
public abstract class LoginItemBackgroundSync : BackgroundSync
{
    protected abstract string? SavedCommand { get; }
    protected abstract void Save(string command);
    protected abstract void Remove();

    /// <summary>Orden guardada para arrancar el servicio (con el formato de cada sistema).</summary>
    protected abstract string CommandLine();

    public override bool IsEnabled => SavedCommand != null;

    public override Task EnableAsync()
    {
        Save(CommandLine());
        if (WorkerHost.FindRunning() == null) StartDetached();
        return Task.CompletedTask;
    }

    public override Task DisableAsync()
    {
        Remove();
        WorkerHost.Stop();
        return Task.CompletedTask;
    }

    public override Task RestartAsync()
    {
        if (WorkerHost.Stop() || IsEnabled) StartDetached();
        return Task.CompletedTask;
    }

    public override Task RefreshAsync()
    {
        if (IsEnabled && SavedCommand != CommandLine()) Save(CommandLine());
        // Tras instalar una versión nueva, o si se cerró: que vuelva a estar en marcha
        if (IsEnabled && WorkerHost.FindRunning() == null) StartDetached();
        return Task.CompletedTask;
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsBackgroundSync : LoginItemBackgroundSync
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "CloudSave";

    public override string LogHint => WorkerHost.LogFile;

    // Formato de la clave Run: cada argumento entre comillas (las rutas de Windows no pueden contener ")
    protected override string CommandLine()
    {
        var (file, args, _) = WorkerCommand();
        return string.Join(' ', new[] { file }.Concat(args).Select(a => "\"" + a + "\""));
    }

    protected override string? SavedCommand
    {
        get
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) as string;
        }
    }

    protected override void Save(string command)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(ValueName, command);
    }

    protected override void Remove()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}

/// <summary>Linux sin systemd: entrada en ~/.config/autostart (estándar de los escritorios).</summary>
public sealed class XdgBackgroundSync : LoginItemBackgroundSync
{
    private static string EntryFile => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "autostart", "cloudsave-worker.desktop");

    public override string LogHint => L.T("(sin registro: arranca CloudSave --worker en una terminal para verlo)");

    protected override string CommandLine()
    {
        var (file, args, _) = WorkerCommand();
        return DesktopEntry.ExecValue(file, args);
    }

    protected override string? SavedCommand =>
        File.Exists(EntryFile)
            ? File.ReadLines(EntryFile).FirstOrDefault(l => l.StartsWith("Exec="))?["Exec=".Length..]
            : null;

    protected override void Save(string command)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(EntryFile)!);
        File.WriteAllText(EntryFile,
            "[Desktop Entry]\nType=Application\nName=CloudSave (segundo plano)\n" +
            $"Exec={command}\nNoDisplay=true\nX-GNOME-Autostart-enabled=true\n");
    }

    protected override void Remove() => File.Delete(EntryFile);
}

/// <summary>macOS: agente de launchd del usuario.</summary>
public sealed class LaunchdBackgroundSync : BackgroundSync
{
    private static string AgentFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "LaunchAgents", LaunchAgent.Label + ".plist");

    private static string Domain => $"gui/{GetUid()}";

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "getuid")]
    private static extern uint GetUid();

    public override bool IsEnabled => File.Exists(AgentFile);
    public override string LogHint => WorkerHost.LogFile;

    private static string CurrentAgent()
    {
        var (file, args, root) = WorkerCommand();
        return LaunchAgent.Build(file, args, root);
    }

    public override async Task EnableAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(AgentFile)!);
        await File.WriteAllTextAsync(AgentFile, CurrentAgent());
        WorkerHost.Stop(); // si había uno arrancado a mano, lo sustituye el de launchd
        try { await RunAsync("launchctl", "bootout", $"{Domain}/{LaunchAgent.Label}"); }
        catch (CloudSaveException) { /* no estaba cargado */ }
        await RunAsync("launchctl", "bootstrap", Domain, AgentFile);
    }

    public override async Task DisableAsync()
    {
        if (!File.Exists(AgentFile)) return;
        try { await RunAsync("launchctl", "bootout", $"{Domain}/{LaunchAgent.Label}"); }
        catch (CloudSaveException) { /* no estaba cargado */ }
        finally { File.Delete(AgentFile); }
    }

    public override Task RestartAsync() =>
        IsEnabled ? RunAsync("launchctl", "kickstart", "-k", $"{Domain}/{LaunchAgent.Label}") : Task.CompletedTask;

    public override async Task RefreshAsync()
    {
        if (!IsEnabled) return;
        var wanted = CurrentAgent();
        if (await File.ReadAllTextAsync(AgentFile) == wanted) return;
        await EnableAsync(); // el programa se ha movido o actualizado
    }
}

public sealed class UnsupportedBackgroundSync : BackgroundSync
{
    public override bool IsSupported => false;
    public override bool IsEnabled => false;
    public override string LogHint => "";
    public override Task EnableAsync() => Task.CompletedTask;
    public override Task DisableAsync() => Task.CompletedTask;
    public override Task RestartAsync() => Task.CompletedTask;
    public override Task RefreshAsync() => Task.CompletedTask;
}
