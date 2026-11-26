using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Smallnotebooks.Localization;

// Tiny request-scoped localizer (uk default, en available). The choice is kept in a cookie.
public sealed class Localizer
{
    public const string CookieName = "insait_lang";
    private readonly IHttpContextAccessor _http;

    public Localizer(IHttpContextAccessor http) => _http = http;

    public string Lang
    {
        get
        {
            var ctx = _http.HttpContext;
            if (ctx is null) return "uk";
            var fromQuery = (ctx.Request.Query["lang"].ToString() ?? "").ToLowerInvariant();
            if (fromQuery is "uk" or "en") return fromQuery;
            var fromCookie = (ctx.Request.Cookies[CookieName] ?? "").ToLowerInvariant();
            return fromCookie is "en" ? "en" : "uk";
        }
    }

    public bool IsEnglish => Lang == "en";

    public string this[string key] => Strings.Get(Lang, key);

    public string Json => JsonSerializer.Serialize(Strings.All(Lang));
}
