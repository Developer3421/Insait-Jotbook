using Microsoft.AspNetCore.Mvc;
using Smallnotebooks.Auth;
using Smallnotebooks.Data;
using Smallnotebooks.Localization;

namespace Smallnotebooks.Pages.Api;

[Route("api/folders")]
[ApiController]
public class FoldersApi : ControllerBase
{
    private readonly LiteDb _db;
    private readonly Localizer _l;
    public FoldersApi(LiteDb db, Localizer l) => (_db, _l) = (db, l);

    private AppUser CurrentUser => AppAuth.RequireUser(HttpContext);

    [HttpGet]
    public IActionResult All() => Ok(_db.Folders.FindAll()
        .Where(f => f.UserId == CurrentUser.Id)
        .OrderBy(f => f.Name)
        .ToList());

    [HttpPost]
    public IActionResult Create([FromBody] FolderDoc doc)
    {
        var name = (doc.Name ?? "").Trim();
        if (name.Length == 0) return BadRequest(new { error = _l["err.folderName"] });
        if (name.Length > 80) name = name[..80];

        var parentId = Normalize(doc.ParentId);
        if (parentId is not null && !OwnsFolder(parentId))
            return NotFound(new { error = _l["err.parentFolder"] });

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        doc.Id = Guid.NewGuid().ToString("N")[..7];
        doc.UserId = CurrentUser.Id;
        doc.ParentId = parentId;
        doc.Name = name;
        doc.Created = now;
        doc.Updated = now;

        _db.Folders.Insert(doc);
        return Ok(doc);
    }

    [HttpPut("{id}")]
    public IActionResult Update(string id, [FromBody] FolderDoc doc)
    {
        var existing = _db.Folders.FindById(id);
        if (existing is null || existing.UserId != CurrentUser.Id) return NotFound();

        var name = (doc.Name ?? existing.Name).Trim();
        if (name.Length == 0) return BadRequest(new { error = _l["err.folderName"] });
        if (name.Length > 80) name = name[..80];

        var parentId = Normalize(doc.ParentId);
        if (parentId is not null && !OwnsFolder(parentId))
            return NotFound(new { error = _l["err.parentFolder"] });
        if (parentId == id || IsDescendant(id, parentId))
            return BadRequest(new { error = _l["err.folderCycle"] });

        existing.Name = name;
        existing.ParentId = parentId;
        existing.Updated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _db.Folders.Update(existing);
        return Ok(existing);
    }

    [HttpDelete("{id}")]
    public IActionResult Delete(string id)
    {
        var existing = _db.Folders.FindById(id);
        if (existing is null || existing.UserId != CurrentUser.Id) return NotFound();

        var all = _db.Folders.FindAll().Where(f => f.UserId == CurrentUser.Id).ToList();
        var toDelete = new HashSet<string> { id };
        bool changed;
        do
        {
            changed = false;
            foreach (var folder in all)
            {
                if (folder.ParentId is not null && toDelete.Contains(folder.ParentId) && toDelete.Add(folder.Id))
                    changed = true;
            }
        } while (changed);

        foreach (var notebook in _db.Notebooks.FindAll()
                     .Where(n => n.UserId == CurrentUser.Id && n.FolderId is not null && toDelete.Contains(n.FolderId))
                     .ToList())
        {
            _db.Notebooks.Delete(notebook.Id);
        }

        foreach (var folderId in toDelete)
            _db.Folders.Delete(folderId);

        return Ok(new { deleted = toDelete.Count });
    }

    private static string? Normalize(string? folderId) =>
        string.IsNullOrWhiteSpace(folderId) ? null : folderId;

    private bool OwnsFolder(string folderId) =>
        _db.Folders.FindById(folderId)?.UserId == CurrentUser.Id;

    private bool IsDescendant(string folderId, string? candidateParentId)
    {
        var guard = 0;
        var current = candidateParentId;
        while (current is not null && guard++ < 1000)
        {
            if (current == folderId) return true;
            current = _db.Folders.FindById(current)?.ParentId;
        }
        return false;
    }
}
