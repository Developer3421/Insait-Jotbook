using Microsoft.AspNetCore.Mvc;
using Smallnotebooks.Auth;
using Smallnotebooks.Data;

namespace Smallnotebooks.Pages.Api;

[Route("api/me")]
[ApiController]
public class AccountApi : ControllerBase
{
    private readonly LiteDb _db;
    public AccountApi(LiteDb db) => _db = db;

    [HttpGet]
    public IActionResult Get()
    {
        var user = AppAuth.RequireUser(HttpContext);
        return Ok(new
        {
            id = user.Id,
            userName = user.UserName,
            displayName = user.DisplayName,
            quotaBytes = user.QuotaBytes,
            usedBytes = _db.Usage(user.Id)
        });
    }
}
