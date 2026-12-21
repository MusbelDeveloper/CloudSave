using System.Diagnostics;
using System.Runtime.InteropServices;
using CloudSave.Core.Configuration;
using CloudSave.Core.Localization;

namespace CloudSave.Core.Services;

/// <summary>
/// Instala una versión nueva ya descargada y comprobada, y vuelve a abrir CloudSave:
///  - Windows: ejecuta el instalador, que cierra CloudSave, cambia los archivos y lo abre
///  - Linux: cambia la AppImage por la nueva en el mismo sitio, para no romper accesos directos
/// En macOS, o si no se instaló con uno de esos paquetes, <see cref="Create"/> devuelve null.
/// </summary>
public sealed class UpdateInstaller
{
    private readonly string? _appImage;

    private UpdateInstaller(string? appImage) => _appImage = appImage;

    /// <summary>Final del nombre del archivo que le toca a este sistema.</summary>
    public string PackageSuffix => _appImage != null ? "-x86_64.AppImage" : "-Setup.exe";

    public static UpdateInstaller? Create()
    {
        if (RuntimeInformation.OSArchitecture != Architecture.X64) return null;
        if (OperatingSystem.IsWindows())
            // El desinstalador al lado: es la copia del instalador, no una carpeta de desarrollo
            return File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe")) ? new UpdateInstaller(null) : null;
        if (OperatingSystem.IsLinux() &&
            FindAppImage(Environment.GetEnvironmentVariable("APPIMAGE"), Environment.GetEnvironmentVariable("APPDIR"),
                AppContext.BaseDirectory) is { } appImage)
            return new UpdateInstaller(appImage);
        return null;
    }

    /// <summary>
    /// La AppImage desde la que se ejecuta CloudSave. Las variables se heredan: si CloudSave se
    /// abre desde otro programa que también es una AppImage, señalan a la de ese programa, y
    /// cambiarla lo destruiría. Por eso CloudSave tiene que estar dentro de su montaje.
    /// </summary>
    public static string? FindAppImage(string? appImage, string? appDir, string baseDirectory)
    {
        if (string.IsNullOrEmpty(appImage) || string.IsNullOrEmpty(appDir) || !File.Exists(appImage)) return null;
        var mount = Path.GetFullPath(appDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(baseDirectory).StartsWith(mount, StringComparison.Ordinal)) return null;
        return File.ResolveLinkTarget(appImage, returnFinalTarget: true)?.FullName ?? Path.GetFullPath(appImage);
    }

    /// <summary>Dónde descargar: en Linux, junto a la AppImage, para cambiarla de un solo paso.</summary>
    public string NewDownloadPath()
    {
        if (_appImage != null)
            return Path.Combine(Path.GetDirectoryName(_appImage)!, $".CloudSave-{Guid.NewGuid():N}.part");
        CleanUp();
        return Path.Combine(Directory.CreateDirectory(WindowsFolder).FullName, $"CloudSave-{Guid.NewGuid():N}-Setup.exe");
    }

    /// <summary>Borra el instalador de una actualización anterior.</summary>
    public void CleanUp()
    {
        if (_appImage != null || !Directory.Exists(WindowsFolder)) return;
        foreach (var file in Directory.EnumerateFiles(WindowsFolder, "CloudSave-*-Setup.exe")) TryDelete(file);
    }

    private static string WindowsFolder => Path.Combine(AppPaths.CacheDir, "update");

    /// <summary>
    /// Deja puesta la versión nueva. En Windows solo prepara: los archivos los cambia el instalador
    /// que lanza <see cref="Relaunch"/>.
    /// </summary>
    public void Install(string downloaded)
    {
        if (_appImage != null) ReplaceAppImage(downloaded, _appImage);
    }

    /// <summary>Lanza el instalador (Windows) o la AppImage nueva (Linux). Después hay que cerrar CloudSave.</summary>
    public void Relaunch(string downloaded)
    {
        var psi = new ProcessStartInfo(_appImage ?? downloaded) { UseShellExecute = false };
        if (_appImage == null)
        {
            // Sin preguntas, con la barra de progreso y los errores a la vista
            foreach (var arg in new[] { "/SILENT", "/NORESTART", "/RELAUNCH=1" }) psi.ArgumentList.Add(arg);
        }
        using var process = Process.Start(psi) ?? throw new CloudSaveException(L.T($"No se pudo ejecutar {psi.FileName}."));
    }

    /// <summary>Cambia la AppImage por la descargada, con los mismos permisos, sin dejarla nunca a medias.</summary>
    public static void ReplaceAppImage(string downloaded, string appImage)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(downloaded, File.GetUnixFileMode(appImage) | UnixFileMode.UserExecute);
        // La que está en marcha sigue abierta: el sistema conserva su contenido hasta que se cierre
        File.Move(downloaded, appImage, overwrite: true);
    }

    public static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* se borrará la próxima vez */ }
    }
}
