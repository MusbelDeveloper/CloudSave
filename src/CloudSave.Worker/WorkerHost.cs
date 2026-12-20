using System.Diagnostics;
using CloudSave.Core.Configuration;
using CloudSave.Core.Services;
using CloudSave.Core.Sync;

namespace CloudSave.Worker;

/// <summary>
/// Arranque del servicio en segundo plano:
///   CloudSave --worker           se queda vigilando (systemd --user en Linux, inicio de sesión en Windows)
///   CloudSave --worker --once    sincroniza todos los juegos una vez y termina
///   CloudSave --stop-worker      para el servicio que esté en marcha
/// </summary>
public static class WorkerHost
{
    public static string PidFile => Path.Combine(AppPaths.DataDir, "worker.pid");
    private static string InstanceLockFile => Path.Combine(AppPaths.DataDir, "worker.lock");
    public static string LogFile => Path.Combine(AppPaths.DataDir, "worker.log");

    public static async Task<int> RunAsync(string[] args)
    {
        var once = args.Contains("--once");

        // Un solo servicio por usuario: si ya hay otro (p. ej. arrancado a mano y por el
        // inicio de sesión), este termina sin hacer nada.
        FileStream? instanceLock = null;
        if (!once)
        {
            try
            {
                instanceLock = new FileStream(InstanceLockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                Console.Error.WriteLine("El servicio de CloudSave ya está en marcha.");
                return 0;
            }
            File.WriteAllText(PidFile, Environment.ProcessId.ToString());
        }

        try
        {
            var hostArgs = args.Where(a => a is not ("--worker" or "--once")).ToArray();
            var builder = Host.CreateApplicationBuilder(hostArgs);
            // El programa es CloudSave, no este ensamblado: la carpeta base es la del ejecutable
            builder.Environment.ContentRootPath = AppContext.BaseDirectory;

            // Con systemd: notifica "listo" (Type=notify) y formatea el log para journald
            builder.Services.AddSystemd();
            // En Windows y macOS no hay journald: el log va a un archivo
            if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
                builder.Logging.AddProvider(new FileLoggerProvider(LogFile));

            var options = CloudSaveOptions.Load();
            builder.Services.AddSingleton(options);
            builder.Services.AddSingleton(options.Worker);
            // Sin navegador: el servicio usa la sesión que se inició desde la interfaz
            builder.Services.AddSingleton(new GoogleDriveService(options.Google, allowInteractiveLogin: false));
            builder.Services.AddSingleton<SyncStateStore>();
            builder.Services.AddSingleton<SyncStatusStore>();
            builder.Services.AddSingleton(sp => new GameService(
                sp.GetRequiredService<GoogleDriveService>(), options.Google,
                syncState: sp.GetRequiredService<SyncStateStore>(), syncStatus: sp.GetRequiredService<SyncStatusStore>()));
            builder.Services.AddSingleton(sp => new SaveSyncService(
                new DriveSaveRemote(sp.GetRequiredService<GoogleDriveService>()),
                sp.GetRequiredService<SyncStateStore>(), options.Sync)
            {
                Status = sp.GetRequiredService<SyncStatusStore>(),
                Source = "worker",
                // Si la interfaz está sincronizando (o esperando a que resuelvas un conflicto),
                // el servicio no espera: lo reintenta en la siguiente vuelta.
                LockTimeout = TimeSpan.FromSeconds(5),
            });
            builder.Services.AddSingleton(new SyncWorkerSettings(RunOnce: once));
            builder.Services.AddHostedService<SyncWorker>();

            using var host = builder.Build();
            await host.Services.GetRequiredService<GameService>().InitializeAsync();
            await host.RunAsync();
            return 0;
        }
        finally
        {
            if (instanceLock != null)
            {
                TryDeletePidFile();
                instanceLock.Dispose();
            }
        }
    }

    /// <summary>Proceso del servicio en marcha, o null.</summary>
    public static Process? FindRunning()
    {
        try
        {
            if (!int.TryParse(File.ReadAllText(PidFile).Trim(), out var pid)) return null;
            var process = Process.GetProcessById(pid);
            // El PID puede haberse reutilizado: tiene que ser este mismo programa
            using var self = Process.GetCurrentProcess();
            return process.ProcessName == self.ProcessName && process.Id != self.Id ? process : null;
        }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Para el servicio que esté en marcha (si lo hay).</summary>
    public static bool Stop()
    {
        using var process = FindRunning();
        if (process == null) return false;
        // En Linux/macOS primero se le pide que termine (SIGTERM): acaba la subida en curso
        if (!OperatingSystem.IsWindows() && SysKill(process.Id, SigTerm) == 0 && process.WaitForExit(10_000))
        {
            TryDeletePidFile();
            return true;
        }
        process.Kill();
        process.WaitForExit(5000);
        TryDeletePidFile();
        return true;
    }

    private static void TryDeletePidFile()
    {
        try { File.Delete(PidFile); } catch (IOException) { }
    }

    private const int SigTerm = 15;

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int SysKill(int pid, int signal);
}
