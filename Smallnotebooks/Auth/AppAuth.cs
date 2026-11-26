using System.Security.Claims;

namespace Smallnotebooks.Auth;

// Cookie authentication constants and helpers. Account metadata still comes
// from accounts/*.env; password hashes and lockout state live in LiteDB.
public static class AppAuth
{
    public const string Scheme = "sn_auth";
    public const string CookieName = "__Host-sn_auth";
    public const string LegacyCookieName = "sn_auth";
    public const string SecurityStampClaim = "sn_stamp";
    public const string SessionStartedClaim = "sn_iat";

    public static AppUser? CurrentUser(HttpContext ctx)
    {
        if (ctx.User.Identity?.IsAuthenticated != true)
            return null;

        var id = ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(id))
            return null;

        var accounts = ctx.RequestServices.GetService(typeof(Accounts)) as Accounts;
        return accounts?.FindById(id);
    }

    public static AppUser RequireUser(HttpContext ctx) =>
        CurrentUser(ctx) ?? throw new InvalidOperationException("No authenticated user.");
}
