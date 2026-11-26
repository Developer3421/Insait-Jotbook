using System.Text;
using LiteDB;
using Smallnotebooks.Auth;

namespace Smallnotebooks.Data;

public class NotebookDoc
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string? FolderId { get; set; }
    public string Name { get; set; } = "";
    public string Paper { get; set; } = "lined";
    public long Updated { get; set; }
    public string Json { get; set; } = "{}";
}

public class FolderDoc
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string? ParentId { get; set; }
    public string Name { get; set; } = "";
    public long Created { get; set; }
    public long Updated { get; set; }
}

public class SettingDoc
{
    public string Id { get; set; } = "";
    public string Json { get; set; } = "{}";
}

public class FileDoc
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Hash { get; set; } = "";
    public string Ext { get; set; } = "";
    public string Mime { get; set; } = "";
    public long Size { get; set; }
    public long Created { get; set; }
}

public class LiteDb : IDisposable
{
    private readonly LiteDatabase _db;
    private readonly Timer _checkpointTimer;
    private readonly object _gate = new();
    private bool _disposed;

    public LiteDb(DataPaths paths, IConfiguration config, Accounts accounts)
    {
        Directory.CreateDirectory(paths.Root);
        var connection = new ConnectionString(config["Storage:LiteDbConnectionString"] ?? "Connection=Shared")
        {
            Filename = paths.Database,
            Connection = ConnectionType.Shared,
            Password = Environment.GetEnvironmentVariable("LITEDB_PASSWORD")
                       ?? Environment.GetEnvironmentVariable("Storage__LiteDbPassword")
        };
        _db = new LiteDatabase(connection);
        // Keep the LiteDB journal small instead of letting it grow for megabytes.
        _db.CheckpointSize = 16;
        Migrate(accounts);
        _db.Checkpoint();
        _checkpointTimer = new Timer(_ => Checkpoint(), null,
            TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
    }

    private void Checkpoint()
    {
        lock (_gate)
        {
            if (_disposed) return;
            try { _db.Checkpoint(); } catch { /* a busy/failed checkpoint must not kill the app */ }
        }
    }

    public ILiteCollection<NotebookDoc> Notebooks => _db.GetCollection<NotebookDoc>("notebooks");
    public ILiteCollection<FolderDoc> Folders => _db.GetCollection<FolderDoc>("folders");
    public ILiteCollection<SettingDoc> Settings => _db.GetCollection<SettingDoc>("settings");
    public ILiteCollection<FileDoc> Files => _db.GetCollection<FileDoc>("files");
    public ILiteCollection<CredentialDoc> Credentials => _db.GetCollection<CredentialDoc>("credentials");

    public static long DocSize(NotebookDoc doc) =>
        Encoding.UTF8.GetByteCount(doc.Json ?? "") + Encoding.UTF8.GetByteCount(doc.Name ?? "");

    public long Usage(string userId) =>
        Notebooks.FindAll().Where(n => n.UserId == userId).Sum(n => DocSize(n)) +
        Files.FindAll().Where(f => f.UserId == userId).Sum(f => f.Size);

    private void Migrate(Accounts accounts)
    {
        Notebooks.EnsureIndex(n => n.UserId);
        Notebooks.EnsureIndex(n => n.FolderId);
        Folders.EnsureIndex(f => f.UserId);
        Folders.EnsureIndex(f => f.ParentId);
        Files.EnsureIndex(f => f.UserId);
        Files.EnsureIndex(f => f.Hash);

        var legacyOwner = accounts.Creator;
        if (legacyOwner is not null)
        {
            // Older single-user notebooks have no owner — give them to the creator.
            foreach (var doc in Notebooks.FindAll().Where(n => string.IsNullOrEmpty(n.UserId)).ToList())
            {
                doc.UserId = legacyOwner.Id;
                doc.FolderId = null;
                Notebooks.Update(doc);
            }

            // Pen/paper settings used to be global ("ui") — scope them to the creator.
            var ui = Settings.FindById("ui");
            if (ui is not null)
            {
                Settings.Upsert(new SettingDoc { Id = legacyOwner.Id + ":ui", Json = ui.Json });
                Settings.Delete("ui");
            }
        }

        // Sessions are now stateless cookies; do not keep old server-side tokens.
        Settings.Delete("session");
        _db.DropCollection("sessions");
    }

    public void Dispose()
    {
        _checkpointTimer.Dispose();
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _db.Checkpoint(); } finally { _db.Dispose(); }
        }
    }
}
