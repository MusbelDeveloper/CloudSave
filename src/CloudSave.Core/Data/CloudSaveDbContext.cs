using CloudSave.Core.Configuration;
using CloudSave.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace CloudSave.Core.Data;

/// <summary>
/// Contexto EF Core sobre SQLite. El mapeo respeta el esquema de la base de datos
/// original (tablas "GDrive" y "Videogames"), así que un CloudSave.db antiguo se
/// puede copiar a AppPaths.DatabaseFile y seguirá funcionando.
/// </summary>
public class CloudSaveDbContext : DbContext
{
    private readonly string _databaseFile;

    public CloudSaveDbContext() : this(AppPaths.DatabaseFile) { }

    public CloudSaveDbContext(string databaseFile)
    {
        _databaseFile = databaseFile;
    }

    public DbSet<Videogame> Videogames => Set<Videogame>();
    public DbSet<DriveFolder> DriveFolders => Set<DriveFolder>();

    protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        if (!options.IsConfigured)
            options.UseSqlite($"Data Source={_databaseFile}");
    }

    /// <summary>Columnas añadidas después de la base de datos original (nombre → tipo SQLite).</summary>
    private static readonly (string Name, string Definition)[] AddedColumns =
    [
        ("fileFilter", "TEXT NULL"),
        ("syncMode", "INTEGER NOT NULL DEFAULT 0"),
        ("platform", "TEXT NULL"),
    ];

    /// <summary>
    /// Crea la base de datos si no existe y añade a una antigua las columnas nuevas (sin
    /// tocar los datos). EnsureCreated no lo hace: solo crea bases de datos vacías.
    /// </summary>
    public async Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        await Database.EnsureCreatedAsync(ct);
        var connection = Database.GetDbConnection();
        var opened = connection.State != System.Data.ConnectionState.Open;
        if (opened) await connection.OpenAsync(ct);
        try
        {
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "PRAGMA table_info(\"Videogames\")";
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    existing.Add(reader.GetString(1));
            }
            foreach (var (name, definition) in AddedColumns)
            {
                if (existing.Contains(name)) continue;
                await using var cmd = connection.CreateCommand();
                // Nombres fijos de esta lista: no llevan nada que venga de fuera
                cmd.CommandText = $"ALTER TABLE \"Videogames\" ADD COLUMN \"{name}\" {definition}";
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
        finally
        {
            if (opened) await connection.CloseAsync();
        }
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<DriveFolder>(e =>
        {
            e.ToTable("GDrive");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            e.Property(x => x.Name).HasColumnName("Name").IsRequired();
            e.Property(x => x.DriveId).HasColumnName("folder").IsRequired();
            e.Property(x => x.ParentId).HasColumnName("ParentId");
        });

        model.Entity<Videogame>(e =>
        {
            e.ToTable("Videogames");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            e.Property(x => x.Name).HasColumnName("name").IsRequired();
            e.Property(x => x.Path).HasColumnName("path");
            e.Property(x => x.PathSave).HasColumnName("pathSave");
            e.Property(x => x.Created).HasColumnName("created");
            e.Property(x => x.Updated).HasColumnName("updated");
            e.Property(x => x.UploadDate).HasColumnName("uploadDate");
            e.Property(x => x.Upload).HasColumnName("upload");
            e.Property(x => x.FolderId).HasColumnName("folder");
            e.Property(x => x.FileFilter).HasColumnName("fileFilter");
            e.Property(x => x.SyncMode).HasColumnName("syncMode");
            e.Property(x => x.Platform).HasColumnName("platform");
            e.HasIndex(x => x.Name).IsUnique();
            e.HasOne(x => x.Folder)
             .WithMany(f => f.Videogames)
             .HasForeignKey(x => x.FolderId)
             .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
