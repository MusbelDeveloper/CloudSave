using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using CloudSave.Core.Localization;

namespace CloudSave.Core.Services;

/// <summary>
/// Versión publicada más reciente que la instalada. <paramref name="Package"/> es el archivo para
/// este sistema, o null si aquí no se puede instalar sola (se abre la página de descarga).
/// </summary>
public sealed record AvailableUpdate(string Version, string Url, UpdatePackage? Package = null);

/// <summary>Archivo de una Release, con el tamaño y la suma SHA-256 que publica GitHub.</summary>
public sealed record UpdatePackage(string Name, Uri Url, long Size, string Sha256);

/// <summary>
/// Mira en GitHub si hay una versión de CloudSave más nueva que la instalada. Solo consulta
/// la última Release pública (no envía nada del usuario). Solo descarga la versión nueva
/// cuando el usuario lo confirma, y comprueba su suma SHA-256 antes de darla por buena.
/// </summary>
public sealed class UpdateService
{
    public const string Repository = "MusbelDeveloper/CloudSave";
    private static readonly Uri LatestRelease = new($"https://api.github.com/repos/{Repository}/releases/latest");

    /// <summary>Versión de este programa (la de la etiqueta con la que se publicó).</summary>
    public static string CurrentVersion { get; } =
        typeof(UpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    // Después de CurrentVersion: los campos estáticos se inicializan en orden y el cliente la usa
    private static readonly HttpClient SharedHttp = CreateClient();

    /// <summary>Más de esto no es un paquete de CloudSave (ocupan unos 40 MB).</summary>
    private const long MaxPackageSize = 500L * 1024 * 1024;
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;

    public UpdateService(HttpClient? http = null) => _http = http ?? SharedHttp;

    /// <summary>
    /// La versión nueva, si la hay. Sin conexión, si GitHub no responde o si no se puede
    /// leer la respuesta, devuelve null: no avisar nunca es un error para el usuario.
    /// </summary>
    /// <param name="packageSuffix">Final del nombre del archivo de este sistema (ver <see cref="UpdateInstaller"/>).</param>
    public async Task<AvailableUpdate?> CheckAsync(string? packageSuffix = null, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.GetAsync(LatestRelease, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = json.RootElement;

            if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
            if (root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return null;
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            var url = root.GetProperty("html_url").GetString() ?? "";

            // Solo se abre una página de este repositorio, nunca otra dirección
            if (!url.StartsWith($"https://github.com/{Repository}/releases/", StringComparison.Ordinal)) return null;

            var latest = tag.TrimStart('v', 'V');
            return IsNewer(latest, CurrentVersion)
                ? new AvailableUpdate(latest, url, packageSuffix == null ? null : FindPackage(root, tag, latest, packageSuffix))
                : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException
                                      or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>El archivo de este sistema, si está en la Release, es de este repositorio y trae su SHA-256.</summary>
    private static UpdatePackage? FindPackage(JsonElement release, string tag, string version, string suffix)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        var name = $"CloudSave-{version}{suffix}";
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != name) continue;
            var url = asset.GetProperty("browser_download_url").GetString();
            var size = asset.GetProperty("size").GetInt64();
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
            const string sha = "sha256:";
            if (url != $"https://github.com/{Repository}/releases/download/{tag}/{name}" ||
                !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                size is <= 0 or > MaxPackageSize ||
                digest == null || !digest.StartsWith(sha, StringComparison.Ordinal) ||
                digest.Length != sha.Length + 64 || !digest.Skip(sha.Length).All(char.IsAsciiHexDigit))
                return null;
            return new UpdatePackage(name, uri, size, digest[sha.Length..]);
        }
        return null;
    }

    /// <summary>
    /// Descarga el paquete en <paramref name="file"/> y comprueba su tamaño y su SHA-256. Si algo
    /// no cuadra o se cancela, borra lo descargado y lanza una excepción.
    /// </summary>
    public async Task DownloadAsync(UpdatePackage package, string file, IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var done = false;
        try
        {
            // Si la conexión se queda parada, no se espera para siempre
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stall.CancelAfter(StallTimeout);
            using var response = await _http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            await using (var input = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false))
            await using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await input.ReadAsync(buffer, stall.Token).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > package.Size) break; // más de lo anunciado: no es el archivo publicado
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), stall.Token).ConfigureAwait(false);
                    progress?.Report((double)total / package.Size);
                    stall.CancelAfter(StallTimeout);
                }
            }
            if (total != package.Size ||
                !Convert.ToHexString(hash.GetHashAndReset()).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new CloudSaveException(L.T("El archivo descargado no coincide con el publicado. No se ha instalado nada."));
            done = true;
        }
        finally
        {
            if (!done) UpdateInstaller.TryDelete(file);
        }
    }

    /// <summary>
    /// ¿Es <paramref name="latest"/> más nueva que <paramref name="current"/>? Versiones del tipo
    /// 1.2.3 o 1.2.3-algo. Una versión de desarrollo (1.2.3-dev.4) es anterior a la 1.2.3.
    /// </summary>
    public static bool IsNewer(string latest, string current)
    {
        if (!TryParse(latest, out var l, out var lPre) || !TryParse(current, out var c, out var cPre)) return false;
        var cmp = l.CompareTo(c);
        if (cmp != 0) return cmp > 0;
        return cPre && !lPre; // misma versión: la definitiva es más nueva que la de desarrollo
    }

    private static bool TryParse(string text, out Version version, out bool prerelease)
    {
        text = text.Split('+')[0]; // sin metadatos de compilación
        var dash = text.IndexOf('-');
        prerelease = dash >= 0;
        var core = prerelease ? text[..dash] : text;
        if (Version.TryParse(core, out var v) && core.Count(ch => ch == '.') == 2)
        {
            version = v;
            return true;
        }
        version = new Version(0, 0, 0);
        return false;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1024 * 1024 };
        // GitHub exige un User-Agent: solo el nombre y la versión del programa
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("CloudSave", CurrentVersion.Split('+')[0]));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }
}
