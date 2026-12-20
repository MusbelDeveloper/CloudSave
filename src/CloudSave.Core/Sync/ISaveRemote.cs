using CloudSave.Core.Services;

namespace CloudSave.Core.Sync;

/// <summary>Una copia de las partidas subida a la nube.</summary>
/// <param name="Partial">
/// Solo tiene algunos archivos de la carpeta (los de un filtro de archivos). Restaurarla sin
/// filtro vaciaría el resto de la carpeta, así que se exige el filtro.
/// </param>
public sealed record RemoteBackup(string Id, string Name, string Hash, DateTime CreatedUtc, string Machine, bool Partial = false);

/// <summary>Dónde se guardan las copias. Interfaz para poder probar la lógica sin Google.</summary>
public interface ISaveRemote
{
    Task<IReadOnlyList<RemoteBackup>> ListAsync(string folderId, CancellationToken ct);
    Task<string> UploadAsync(string folderId, string zipPath, string name, IDictionary<string, string> properties, CancellationToken ct);
    Task DownloadAsync(string fileId, string targetPath, CancellationToken ct);
    Task DeleteAsync(string fileId, CancellationToken ct);
}

/// <summary>Copias guardadas como .zip dentro de la carpeta del juego en Google Drive.</summary>
public sealed class DriveSaveRemote(GoogleDriveService drive) : ISaveRemote
{
    public const string HashKey = "cloudsave_hash";
    public const string CreatedKey = "cloudsave_utc";
    public const string MachineKey = "cloudsave_machine";
    public const string PartialKey = "cloudsave_partial";

    public async Task<IReadOnlyList<RemoteBackup>> ListAsync(string folderId, CancellationToken ct)
    {
        var files = await drive.ListFilesAsync(folderId, ct).ConfigureAwait(false);
        var result = new List<RemoteBackup>();
        foreach (var f in files)
        {
            // Solo cuentan los zip creados por CloudSave (llevan la huella en appProperties)
            if (f.AppProperties == null || !f.AppProperties.TryGetValue(HashKey, out var hash)) continue;
            f.AppProperties.TryGetValue(CreatedKey, out var created);
            f.AppProperties.TryGetValue(MachineKey, out var machine);
            var createdUtc = DateTime.TryParse(created, null, System.Globalization.DateTimeStyles.RoundtripKind, out var d)
                ? d.ToUniversalTime() : DateTime.MinValue;
            var partial = f.AppProperties.TryGetValue(PartialKey, out var p) && p == "1";
            result.Add(new RemoteBackup(f.Id, f.Name, hash, createdUtc, machine ?? "", partial));
        }
        return result;
    }

    public async Task<string> UploadAsync(string folderId, string zipPath, string name,
        IDictionary<string, string> properties, CancellationToken ct)
    {
        await using var stream = File.OpenRead(zipPath);
        return await drive.UploadFileAsync(stream, name, "application/zip", folderId, properties, ct).ConfigureAwait(false);
    }

    public async Task DownloadAsync(string fileId, string targetPath, CancellationToken ct)
    {
        await using var stream = File.Create(targetPath);
        await drive.DownloadAsync(fileId, stream, ct).ConfigureAwait(false);
    }

    public Task DeleteAsync(string fileId, CancellationToken ct) => drive.DeleteAsync(fileId, ct);
}
