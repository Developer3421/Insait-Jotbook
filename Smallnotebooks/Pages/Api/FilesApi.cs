using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using Smallnotebooks.Auth;
using Smallnotebooks.Data;
using Smallnotebooks.Localization;

namespace Smallnotebooks.Pages.Api;

[Route("api/files")]
[ApiController]
public class FilesApi : ControllerBase
{
    private readonly FileStore _files;
    private readonly Localizer _l;

    public FilesApi(FileStore files, Localizer l) => (_files, _l) = (files, l);

    private AppUser CurrentUser => AppAuth.RequireUser(HttpContext);

    [HttpPost]
    public async Task<IActionResult> Upload(CancellationToken ct)
    {
        var user = CurrentUser;

        if (Request.ContentLength is long length && length > _files.MaxUploadBytes)
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new
            {
                error = _l["err.fileTooLarge"],
                max = _files.MaxUploadBytes
            });

        try
        {
            var saved = await _files.SaveAsync(user, Request.Body, ct);
            return Ok(new
            {
                id = saved.Doc.Id,
                url = saved.Url,
                size = saved.Doc.Size,
                mime = saved.Doc.Mime
            });
        }
        catch (UploadTooLargeException)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new
            {
                error = _l["err.fileTooLarge"],
                max = _files.MaxUploadBytes
            });
        }
        catch (UploadNotImageException)
        {
            return StatusCode(StatusCodes.Status415UnsupportedMediaType, new { error = _l["err.fileType"] });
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
    }

    [HttpGet("{id}")]
    public IActionResult Get(string id)
    {
        var stored = _files.Find(CurrentUser, id);
        if (stored is null) return NotFound();

        Response.Headers["Cache-Control"] = "private,max-age=31536000,immutable";
        Response.Headers["X-Content-Type-Options"] = "nosniff";

        return PhysicalFile(
            stored.Path,
            stored.Doc.Mime,
            fileDownloadName: null,
            enableRangeProcessing: true,
            lastModified: DateTimeOffset.FromUnixTimeMilliseconds(stored.Doc.Created),
            entityTag: new EntityTagHeaderValue('"' + stored.Doc.Hash + '"'));
    }
}
