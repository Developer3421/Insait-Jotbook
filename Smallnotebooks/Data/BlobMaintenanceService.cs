using Smallnotebooks.Auth;

namespace Smallnotebooks.Data;

// Moves legacy inline images out of notebook JSON on startup and periodically
// removes blobs that no notebook references any more.
public sealed class BlobMaintenanceService : BackgroundService
{
    private readonly LiteDb _db;
    private readonly FileStore _files;
    private readonly Accounts _accounts;
    private readonly ILogger<BlobMaintenanceService> _log;

    public BlobMaintenanceService(
        LiteDb db,
        FileStore files,
        Accounts accounts,
        ILogger<BlobMaintenanceService> log)
    {
        _db = db;
        _files = files;
        _accounts = accounts;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Do not delay host startup; the app can serve data while this runs.
        await Task.Yield();

        await MigrateLegacyImagesAsync(stoppingToken);
        await SweepAsync(stoppingToken);

        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await SweepAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task MigrateLegacyImagesAsync(CancellationToken ct)
    {
        List<NotebookDoc> docs;
        try
        {
            docs = _db.Notebooks.FindAll()
                .Where(n => (n.Json ?? "").Contains("data:image", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not scan notebooks for legacy inline images.");
            return;
        }

        var migrated = 0;
        foreach (var doc in docs)
        {
            ct.ThrowIfCancellationRequested();

            var user = _accounts.FindById(doc.UserId);
            if (user is null) continue;

            try
            {
                var json = doc.Json ?? "{}";
                var next = await NotebookContent.MigrateInlineImagesAsync(json, user, _files, ct);
                if (!string.Equals(next, json, StringComparison.Ordinal))
                {
                    doc.Json = next;
                    _db.Notebooks.Update(doc);
                    migrated++;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Inline image migration failed for notebook {NotebookId}.", doc.Id);
            }
        }

        if (migrated > 0)
            _log.LogInformation("Moved inline images from {Count} notebook(s) to the blob store.", migrated);
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        try
        {
            await _files.GcAsync(ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Blob store cleanup failed.");
        }
    }
}
