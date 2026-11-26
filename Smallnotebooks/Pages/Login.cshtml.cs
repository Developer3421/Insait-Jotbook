using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Smallnotebooks.Auth;
using Smallnotebooks.Localization;

namespace Smallnotebooks.Pages;

[AllowAnonymous]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public class LoginModel : PageModel
{
    private const int MaxPasswordLength = 1024;

    private readonly Accounts _accounts;
    private readonly CredentialStore _credentials;
    private readonly Localizer _l;

    public LoginModel(Accounts accounts, CredentialStore credentials, Localizer l)
    {
        _accounts = accounts;
        _credentials = credentials;
        _l = l;
    }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    [BindProperty]
    public string? Username { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    public string? Error { get; set; }

    public IActionResult OnGet()
    {
        if (User.Identity?.IsAuthenticated == true)
            return Redirect("/");

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var username = Username?.Trim();
        var password = Password ?? "";

        if (string.IsNullOrEmpty(username) || password.Length == 0 || password.Length > MaxPasswordLength)
        {
            _credentials.Burn(password);
            return Fail();
        }

        var account = _accounts.Find(username);
        if (account is null)
        {
            _credentials.Burn(password);
            return Fail();
        }

        var result = _credentials.Verify(account, password);
        if (result != PasswordCheckResult.Success)
            return Fail();

        var doc = _credentials.Get(account.Id);
        if (doc is null || string.IsNullOrWhiteSpace(doc.SecurityStamp))
            return Fail();

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, account.Id),
            new(ClaimTypes.Name, account.UserName),
            new(AppAuth.SecurityStampClaim, doc.SecurityStamp),
            new(AppAuth.SessionStartedClaim,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture))
        };

        var identity = new ClaimsIdentity(claims, AppAuth.Scheme);
        var principal = new ClaimsPrincipal(identity);

        await HttpContext.SignInAsync(AppAuth.Scheme, principal, new AuthenticationProperties
        {
            IsPersistent = true,
            AllowRefresh = true
        });

        return Redirect(Url.IsLocalUrl(ReturnUrl) ? ReturnUrl! : "/");
    }

    public async Task<IActionResult> OnPostLogoutAsync()
    {
        await HttpContext.SignOutAsync(AppAuth.Scheme);
        Response.Cookies.Delete(AppAuth.LegacyCookieName);
        return Redirect("/Login");
    }

    private IActionResult Fail()
    {
        Error = _l["login.error"];
        Password = null;
        return Page();
    }
}
