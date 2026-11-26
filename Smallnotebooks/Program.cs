using System.Net;
using System.Security.Claims;
using AspNetCoreRateLimit;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Smallnotebooks.Auth;
using Smallnotebooks.Data;
using Smallnotebooks.Localization;

namespace Smallnotebooks;

public class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = ResolveContentRoot(args)
        });
        var config = builder.Configuration;

        using var startupLoggerFactory = LoggerFactory.Create(logging => logging.AddConsole());
        var startupLog = startupLoggerFactory.CreateLogger("Startup");

        var fileConfig = new ConfigurationBuilder()
            .SetBasePath(builder.Environment.ContentRootPath)
            .AddJsonFile("appsettings.json", optional: false)
            .AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.json", optional: true)
            .Build();
        var configuredDataDir = fileConfig["Storage:DataDir"];
        string dataDir;
        if (!string.IsNullOrWhiteSpace(configuredDataDir))
        {
            dataDir = configuredDataDir;
        }
        else if (builder.Environment.IsProduction())
        {
            startupLog.LogCritical("Storage:DataDir is required in Production. Set it in appsettings.Production.json (for example /var/lib/smallnotebooks).");
            throw new InvalidOperationException("Storage:DataDir is required in Production. Set it in appsettings.Production.json.");
        }
        else
        {
            dataDir = Path.Combine(builder.Environment.ContentRootPath, "App_Data");
        }

        var dataPaths = new DataPaths(dataDir);

        if (builder.Environment.IsProduction())
        {
            var relative = Path.GetRelativePath(builder.Environment.ContentRootPath, dataPaths.Root);
            if (relative == "." || (!Path.IsPathRooted(relative) && relative != ".." &&
                                    !relative.StartsWith(".." + Path.DirectorySeparatorChar)))
            {
                startupLog.LogCritical("Storage:DataDir ({DataDir}) must be outside the application code directory ({ContentRoot}).",
                    dataPaths.Root, builder.Environment.ContentRootPath);
                throw new InvalidOperationException("Storage:DataDir must be outside the application code directory.");
            }
        }

        Directory.CreateDirectory(dataPaths.Root);
        Directory.CreateDirectory(dataPaths.Files);
        Directory.CreateDirectory(dataPaths.Temp);
        Directory.CreateDirectory(dataPaths.Keys);

        var probe = Path.Combine(dataPaths.Root, ".write-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            startupLog.LogCritical(ex, "Data directory {DataDir} is not writable by the service account.", dataPaths.Root);
            throw;
        }

        builder.Services.AddSingleton(dataPaths);

        // Account names + passwords are read from accounts/*.env and reloaded when the files change.
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<Localizer>();
        builder.Services.AddSingleton(sp =>
            new Accounts(sp.GetRequiredService<IWebHostEnvironment>().ContentRootPath));

        builder.Services.AddSingleton<LiteDb>();
        builder.Services.AddSingleton<FileStore>();
        builder.Services.AddHostedService<BlobMaintenanceService>();

        // Password hashing + lockout state (Variant B: accounts stay in accounts/*.env).
        builder.Services.Configure<AuthOptions>(config.GetSection("Auth"));
        builder.Services.Configure<PasswordHasherOptions>(o =>
            o.IterationCount = config.GetValue<int?>("PasswordHashing:IterationCount") ?? 210_000);
        builder.Services.AddSingleton<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();
        builder.Services.AddSingleton<CredentialStore>();
        builder.Services.AddHostedService<CredentialSeeder>();

        // Reverse proxy (nginx). KnownProxies/KnownNetworks must contain the proxy
        // addresses; loopback is used when the section is empty.
        var forwarded = config.GetSection("ForwardedHeaders");
        var trustAllProxies = forwarded.GetValue<bool>("TrustAllProxies");
        var knownProxies = forwarded.GetSection("KnownProxies").Get<string[]>() ?? [];
        var knownNetworks = forwarded.GetSection("KnownNetworks").Get<string[]>() ?? [];
        var trustedProxies = new HashSet<IPAddress>();
        var trustedNetworks = new List<System.Net.IPNetwork>();

        if (!trustAllProxies)
        {
            if (knownProxies.Length == 0 && knownNetworks.Length == 0)
                knownProxies = ["127.0.0.1", "::1"];

            foreach (var proxy in knownProxies)
            {
                if (IPAddress.TryParse(proxy, out var address))
                    trustedProxies.Add(NormalizeIp(address));
            }

            foreach (var network in knownNetworks)
            {
                if (TryParseNetwork(network, out var parsed))
                    trustedNetworks.Add(parsed);
            }
        }

        builder.Services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            o.ForwardLimit = 1;
            o.KnownProxies.Clear();
            o.KnownIPNetworks.Clear();

            if (!trustAllProxies)
            {
                foreach (var proxy in trustedProxies)
                    o.KnownProxies.Add(proxy);
                foreach (var network in trustedNetworks)
                    o.KnownIPNetworks.Add(network);
            }
        });

        // IP rate limiting (AspNetCoreRateLimit).
        builder.Services.AddMemoryCache();
        builder.Services.Configure<IpRateLimitOptions>(config.GetSection("IpRateLimiting"));
        builder.Services.Configure<IpRateLimitPolicies>(config.GetSection("IpRateLimitPolicies"));
        builder.Services.AddInMemoryRateLimiting();
        builder.Services.AddSingleton<IRateLimitConfiguration, IpOnlyRateLimitConfiguration>();

        // Cookie authentication for Razor Pages + API.
        var authOptions = config.GetSection("Auth").Get<AuthOptions>() ?? new AuthOptions();
        builder.Services.AddAuthentication(AppAuth.Scheme)
            .AddCookie(AppAuth.Scheme, options =>
            {
                options.Cookie.Name = AppAuth.CookieName;
                options.Cookie.HttpOnly = true;
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.Path = "/";
                options.Cookie.IsEssential = true;
                options.ExpireTimeSpan = TimeSpan.FromDays(authOptions.CookieDays);
                options.SlidingExpiration = true;
                options.LoginPath = "/Login";
                options.LogoutPath = "/Login";
                options.AccessDeniedPath = "/Login";
                options.ReturnUrlParameter = "returnUrl";

                options.Events.OnRedirectToLogin = context =>
                {
                    if (context.Request.Path.StartsWithSegments("/api"))
                    {
                        var l = context.HttpContext.RequestServices.GetRequiredService<Localizer>();
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return context.Response.WriteAsJsonAsync(new { error = l["err.unauthorized"] });
                    }

                    // A missing asset must never be answered with the sign-in page:
                    // the browser would then parse HTML as CSS/JS and the UI breaks.
                    if (IsStaticAssetPath(context.HttpContext.Request))
                    {
                        context.Response.StatusCode = StatusCodes.Status404NotFound;
                        return Task.CompletedTask;
                    }

                    context.Response.Redirect(context.RedirectUri);
                    return Task.CompletedTask;
                };

                options.Events.OnRedirectToAccessDenied = context =>
                {
                    if (context.Request.Path.StartsWithSegments("/api"))
                    {
                        var l = context.HttpContext.RequestServices.GetRequiredService<Localizer>();
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return context.Response.WriteAsJsonAsync(new { error = l["err.unauthorized"] });
                    }

                    context.Response.Redirect(context.RedirectUri);
                    return Task.CompletedTask;
                };

                options.Events.OnValidatePrincipal = async context =>
                {
                    var principal = context.Principal;
                    var id = principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                    var stamp = principal?.FindFirst(AppAuth.SecurityStampClaim)?.Value;
                    var startedRaw = principal?.FindFirst(AppAuth.SessionStartedClaim)?.Value;

                    var accounts = context.HttpContext.RequestServices.GetRequiredService<Accounts>();
                    var credentials = context.HttpContext.RequestServices.GetRequiredService<CredentialStore>();
                    var user = accounts.FindById(id);
                    var doc = string.IsNullOrWhiteSpace(id) ? null : credentials.Get(id);

                    var valid = user is not null
                                && doc is not null
                                && !string.IsNullOrWhiteSpace(doc.SecurityStamp)
                                && string.Equals(stamp, doc.SecurityStamp, StringComparison.Ordinal);

                    if (valid && long.TryParse(startedRaw, out var started))
                    {
                        var age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - started;
                        valid = age <= TimeSpan.FromDays(authOptions.AbsoluteCookieDays).TotalSeconds;
                    }
                    else
                    {
                        valid = false;
                    }

                    if (!valid)
                    {
                        context.RejectPrincipal();
                        await context.HttpContext.SignOutAsync(AppAuth.Scheme);
                    }
                };
            });

        builder.Services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .AddAuthenticationSchemes(AppAuth.Scheme)
                .RequireAuthenticatedUser()
                .Build();
        });

        builder.Services.AddHsts(options =>
        {
            options.Preload = false;
            options.IncludeSubDomains = true;
            options.MaxAge = TimeSpan.FromDays(365);
        });

        builder.Services.AddDataProtection()
            .SetApplicationName("Smallnotebooks")
            .PersistKeysToFileSystem(new DirectoryInfo(dataPaths.Keys));

        builder.Services.AddRazorPages();
        builder.Services.AddControllers();

        var app = builder.Build();

        app.UseForwardedHeaders();

        // Do not let a client-supplied X-Real-IP bypass rate limiting when it
        // connects directly instead of through the configured proxy.
        app.Use(async (context, next) =>
        {
            if (!trustAllProxies)
            {
                var remote = context.Connection.RemoteIpAddress;
                if (remote is null || !IsTrustedProxy(remote, trustedProxies, trustedNetworks))
                    context.Request.Headers.Remove("X-Real-IP");
            }

            await next(context);
        });

        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/Error");
            app.UseHsts();
        }

        app.UseHttpsRedirection();

        // ── Browser caching for static files ──
        // fingerprinted (?v=hash) → 1 year immutable; plain → 1 day.
        // ETag + Last-Modified stay on: revalidation via 304 keeps traffic minimal.
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = static ctx =>
            {
                var req = ctx.Context.Request;
                var res = ctx.Context.Response;
                if (req.Query.ContainsKey("v"))
                    res.Headers.CacheControl = "public,max-age=31536000,immutable";
                else
                    res.Headers.CacheControl = "public,max-age=86400";
            }
        });

        // Must run before UseAuthentication, and after static files so assets are not counted.
        app.UseIpRateLimiting();

        app.UseRouting();

        app.UseAuthentication();
        app.UseAuthorization();

        app.MapRazorPages();
        app.MapControllers();

        app.Run();
    }

    private static string? ResolveContentRoot(string[] args)
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_CONTENTROOT")))
            return null;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--contentRoot", StringComparison.OrdinalIgnoreCase))
                return null;
        }

        var current = Directory.GetCurrentDirectory();
        if (Directory.Exists(Path.Combine(current, "wwwroot")))
            return null;

        var baseDir = AppContext.BaseDirectory;
        if (Directory.Exists(Path.Combine(baseDir, "wwwroot")))
            return baseDir;

        // A non-published Debug/Release .exe launched from bin/ has no wwwroot next to it.
        var candidate = baseDir;
        for (var i = 0; i < 4; i++)
        {
            candidate = Path.GetFullPath(Path.Combine(candidate, ".."));
            if (Directory.Exists(Path.Combine(candidate, "wwwroot")))
                return candidate;
        }

        return null;
    }

    private static bool IsStaticAssetPath(HttpRequest request)
    {
        var path = request.Path.Value ?? string.Empty;
        return path.StartsWith("/css/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/js/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/lib/", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".woff2", StringComparison.OrdinalIgnoreCase);
    }

    private static IPAddress NormalizeIp(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static bool IsTrustedProxy(
        IPAddress remote,
        HashSet<IPAddress> proxies,
        List<System.Net.IPNetwork> networks)
    {
        remote = NormalizeIp(remote);
        return proxies.Contains(remote) || networks.Any(n => n.Contains(remote));
    }

    private static bool TryParseNetwork(string value, out System.Net.IPNetwork network)
    {
        network = default;
        var parts = value.Split('/', 2);
        if (parts.Length != 2
            || !IPAddress.TryParse(parts[0], out var address)
            || !int.TryParse(parts[1], out var prefix))
        {
            return false;
        }

        try
        {
            network = new System.Net.IPNetwork(NormalizeIp(address), prefix);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }
}
