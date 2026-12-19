using System.Security;
using System.Text;

namespace CloudSave.Worker;

/// <summary>
/// Agente de launchd (macOS) que arranca «CloudSave --worker» al iniciar sesión:
/// ~/Library/LaunchAgents/io.github.musbeldeveloper.cloudsave.worker.plist. No necesita
/// permisos de administrador.
/// </summary>
public static class LaunchAgent
{
    public const string Label = "io.github.musbeldeveloper.cloudsave.worker";

    public static string Build(string file, IEnumerable<string> args, string? dotnetRoot, string? logFile = null)
    {
        static string X(string s) => SecurityElement.Escape(s) ?? "";
        var sb = new StringBuilder();
        sb.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        sb.AppendLine("""<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">""");
        sb.AppendLine("""<!-- Creado por CloudSave (Ajustes → Sincronizar en segundo plano). No lo edites a mano. -->""");
        sb.AppendLine("""<plist version="1.0">""");
        sb.AppendLine("<dict>");
        sb.AppendLine($"  <key>Label</key><string>{Label}</string>");
        sb.AppendLine("  <key>ProgramArguments</key>");
        sb.AppendLine("  <array>");
        foreach (var a in new[] { file }.Concat(args))
            sb.AppendLine($"    <string>{X(a)}</string>");
        sb.AppendLine("  </array>");
        if (dotnetRoot != null)
        {
            sb.AppendLine("  <key>EnvironmentVariables</key>");
            sb.AppendLine($"  <dict><key>DOTNET_ROOT</key><string>{X(dotnetRoot)}</string></dict>");
        }
        sb.AppendLine("  <key>RunAtLoad</key><true/>");
        // Si se cae, launchd lo vuelve a arrancar; si se para bien (Ajustes), no
        sb.AppendLine("  <key>KeepAlive</key><dict><key>SuccessfulExit</key><false/></dict>");
        sb.AppendLine("  <key>ThrottleInterval</key><integer>30</integer>");
        sb.AppendLine("  <key>ProcessType</key><string>Background</string>");
        sb.AppendLine("  <key>LowPriorityIO</key><true/>");
        sb.AppendLine("  <key>Nice</key><integer>10</integer>");
        if (logFile != null)
        {
            sb.AppendLine($"  <key>StandardErrorPath</key><string>{X(logFile)}</string>");
        }
        sb.AppendLine("</dict>");
        sb.AppendLine("</plist>");
        return sb.ToString();
    }
}
