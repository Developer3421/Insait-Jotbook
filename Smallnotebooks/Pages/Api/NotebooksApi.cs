using Microsoft.AspNetCore.Mvc;
using Smallnotebooks.Auth;
using Smallnotebooks.Data;
using Smallnotebooks.Localization;

namespace Smallnotebooks.Pages.Api;

[Route("api/notebooks")]
[ApiController]
public class NotebooksApi : ControllerBase
{
    private readonly LiteDb _db;
    private readonly FileStore _files;
    private readonly Localizer _l;
    public NotebooksApi(LiteDb db, FileStore files, Localizer l) => (_db, _files, _l) = (db, files, l);

    private AppUser CurrentUser => AppAuth.RequireUser(HttpContext);

    [HttpGet]
    public IActionResult All() => Ok(_db.Notebooks.FindAll()
        .Where(n => n.UserId == CurrentUser.Id)
        .OrderByDescending(n => n.Updated)
        .ToList());

    [HttpGet("{id}")]
    public IActionResult One(string id)
    {
        var d = _db.Notebooks.FindById(id);
        if (d is null || d.UserId != CurrentUser.Id) return NotFound();
        return Ok(d);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] NotebookDoc doc)
    {
        doc.Id = string.IsNullOrWhiteSpace(doc.Id) ? Guid.NewGuid().ToString("N")[..7] : doc.Id;
        if (_db.Notebooks.FindById(doc.Id) is not null)
            doc.Id = Guid.NewGuid().ToString("N")[..7];

        var user = CurrentUser;
        doc.UserId = user.Id;
        doc.FolderId = NormalizeFolder(doc.FolderId);
        if (!OwnsFolder(doc.FolderId)) return NotFound(new { error = _l["err.notebookFolder"] });
        doc.Json ??= "{}";
        doc.Updated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var migrateError = await MigrateInlineAsync(doc, user);
        if (migrateError is not null) return migrateError;

        var quotaError = QuotaError(doc, existing: null);
        if (quotaError is not null) return quotaError;

        _db.Notebooks.Upsert(doc);
        return Ok(doc);
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(string id, [FromBody] NotebookDoc doc)
    {
        var existing = _db.Notebooks.FindById(id);
        if (existing is null || existing.UserId != CurrentUser.Id) return NotFound();

        var user = CurrentUser;
        doc.Id = id;
        doc.UserId = user.Id;
        doc.FolderId = string.IsNullOrWhiteSpace(doc.FolderId) ? existing.FolderId : NormalizeFolder(doc.FolderId);
        if (!OwnsFolder(doc.FolderId)) return NotFound(new { error = _l["err.notebookFolder"] });
        doc.Json ??= "{}";
        doc.Updated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var migrateError = await MigrateInlineAsync(doc, user);
        if (migrateError is not null) return migrateError;

        var quotaError = QuotaError(doc, existing);
        if (quotaError is not null) return quotaError;

        _db.Notebooks.Upsert(doc);
        return Ok(doc);
    }

    private async Task<IActionResult?> MigrateInlineAsync(NotebookDoc doc, AppUser user)
    {
        try
        {
            doc.Json = await NotebookContent.MigrateInlineImagesAsync(
                doc.Json,
                user,
                _files,
                HttpContext.RequestAborted);
            return null;
        }
        catch (QuotaExceededException ex)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new
            {
                error = _l["err.quota"],
                used = ex.Used,
                quota = ex.Quota
            });
        }
        catch (UploadTooLargeException)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = _l["err.fileTooLarge"] });
        }
        catch (UploadNotImageException)
        {
            return StatusCode(StatusCodes.Status415UnsupportedMediaType, new { error = _l["err.fileType"] });
        }
    }

    [HttpDelete("{id}")]
    public IActionResult Delete(string id)
    {
        var d = _db.Notebooks.FindById(id);
        if (d is null || d.UserId != CurrentUser.Id) return NotFound();
        return Ok(_db.Notebooks.Delete(id));
    }

    [HttpGet("/api/settings/{key}")]
    public IActionResult GetSetting(string key)
    {
        var s = _db.Settings.FindById(SettingId(key));
        return Ok(new { id = key, json = s?.Json ?? "{}" });
    }

    [HttpPut("/api/settings/{key}")]
    public IActionResult PutSetting(string key, [FromBody] Dictionary<string, string> body)
    {
        _db.Settings.Upsert(new SettingDoc { Id = SettingId(key), Json = body.GetValueOrDefault("json", "{}") });
        return Ok();
    }

    private string SettingId(string key) => CurrentUser.Id + ":" + key;

    private string? NormalizeFolder(string? folderId) =>
        string.IsNullOrWhiteSpace(folderId) ? null : folderId;

    private bool OwnsFolder(string? folderId) =>
        folderId is null || _db.Folders.FindById(folderId)?.UserId == CurrentUser.Id;

    private IActionResult? QuotaError(NotebookDoc doc, NotebookDoc? existing)
    {
        var used = _db.Usage(CurrentUser.Id) - (existing is null ? 0 : LiteDb.DocSize(existing)) + LiteDb.DocSize(doc);
        if (used <= CurrentUser.QuotaBytes) return null;
        return StatusCode(StatusCodes.Status413PayloadTooLarge, new
        {
            error = _l["err.quota"],
            used,
            quota = CurrentUser.QuotaBytes
        });
    }
}
