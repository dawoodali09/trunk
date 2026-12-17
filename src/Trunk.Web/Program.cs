using System.Net;
using System.Threading.RateLimiting;
using Trunk.Web.Data;
using Trunk.Web.Domain;
using Trunk.Web.Infrastructure;
using Trunk.Web.LegacyImport;
using Trunk.Web.Options;
using Trunk.Web.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

// Maintenance commands take their own flags, which the configuration command-line provider would misread.
var isImport = LegacyImportCommand.IsInvocation(args);
var builder = WebApplication.CreateBuilder(isImport ? [] : args);
var services = builder.Services;

services.AddOptions<StorageOptions>().BindConfiguration(StorageOptions.Section)
    .Validate(o => o.ChunkSizeBytes is >= 1024 and <= 16 * 1024 * 1024, "Storage:ChunkSizeBytes must be between 1 KB and 16 MB.")
    .Validate(o => o.MaxFileSizeBytes >= 0, "Storage:MaxFileSizeBytes must be 0 (no limit) or positive.")
    .ValidateOnStart();
services.AddOptions<BrandOptions>().BindConfiguration(BrandOptions.Section);
services.AddOptions<SetupOptions>().BindConfiguration(SetupOptions.Section);
services.AddOptions<DatabaseOptions>().BindConfiguration(DatabaseOptions.Section);
services.AddSingleton(TimeProvider.System);

services.AddDbContext<AppDbContext>((sp, options) =>
{
    var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString("Default");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException("ConnectionStrings:Default is not configured.");
    }

    DatabaseSetup.Configure(options, sp.GetRequiredService<IOptions<DatabaseOptions>>().Value.Provider, connectionString);
});

services.AddIdentity<ApplicationUser, IdentityRole>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.Password.RequiredLength = 12;
        o.Password.RequiredUniqueChars = 4;
        o.Password.RequireDigit = false;
        o.Password.RequireLowercase = false;
        o.Password.RequireUppercase = false;
        o.Password.RequireNonAlphanumeric = false;
        o.Lockout.AllowedForNewUsers = true;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        o.SignIn.RequireConfirmedAccount = false;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager<AppSignInManager>()
    .AddDefaultTokenProviders();

services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = ".Trunk.Auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.LoginPath = "/account/login";
    o.LogoutPath = "/account/logout";
    o.AccessDeniedPath = "/account/access-denied";
    o.ExpireTimeSpan = TimeSpan.FromHours(8);
    o.SlidingExpiration = true;
    o.Events.OnRedirectToLogin = ctx => ApiAwareRedirect(ctx, StatusCodes.Status401Unauthorized);
    o.Events.OnRedirectToAccessDenied = ctx => ApiAwareRedirect(ctx, StatusCodes.Status403Forbidden);
});

services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
    .Configure<IConfiguration>((o, config) => o.Cookie.SecurePolicy = CookiePolicy(config));

services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(1));

services.AddAntiforgery(o =>
{
    o.HeaderName = "X-CSRF-TOKEN";
    o.Cookie.Name = ".Trunk.Af";
    o.Cookie.SameSite = SameSiteMode.Strict;
});
services.AddOptions<AntiforgeryOptions>()
    .Configure<IConfiguration>((o, config) => o.Cookie.SecurePolicy = CookiePolicy(config));

// Behind Cloudflare the container only listens on http, so the HTTPS port cannot be discovered and
// redirection would silently do nothing (plain-http requests then fail on Secure cookies). Production sets 443.
services.AddOptions<HttpsRedirectionOptions>()
    .Configure<IConfiguration>((o, config) => o.HttpsPort ??= config.GetValue<int?>("Security:HttpsPort"));

services.AddDataProtection().SetApplicationName("Trunk");
services.AddOptions<KeyManagementOptions>()
    .Configure<IHostEnvironment, IConfiguration, ILoggerFactory>((o, env, config, loggers) =>
    {
        var keys = PathResolver.Resolve(env.ContentRootPath, config["DataProtection:KeysPath"] ?? "App_Data/keys");
        Directory.CreateDirectory(keys);
        o.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(keys), loggers);
    });

services.AddOptions<ForwardedHeadersOptions>().Configure<IConfiguration>((o, config) =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    var forHeader = config["ReverseProxy:ForwardedForHeader"];
    if (!string.IsNullOrWhiteSpace(forHeader))
    {
        o.ForwardedForHeaderName = forHeader;
    }

    foreach (var cidr in config.GetSection("ReverseProxy:KnownNetworks").Get<string[]>() ?? [])
    {
        o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
    }
});

services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(RateLimitPolicies.Auth, ctx =>
    {
        var limit = ctx.RequestServices.GetRequiredService<IConfiguration>().GetValue("Security:AuthRequestsPerMinute", 10);
        return RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    });
});

services.AddControllersWithViews(o => o.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()));
services.AddProblemDetails();
services.AddHealthChecks();

services.AddSingleton<IFileStore, LocalFileStore>();
services.AddSingleton<SetupService>();
services.AddSingleton<UploadCompletionTracker>();
services.AddScoped<UploadService>();
services.AddScoped<FileLibraryService>();
services.AddScoped<UserAdminService>();
services.AddScoped<LegacyImporter>();
services.AddHostedService<UploadCleanupService>();

var app = builder.Build();

app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseWhen(IsApi, api => api.UseExceptionHandler());
    app.UseWhen(ctx => !IsApi(ctx), pages => pages.UseExceptionHandler("/home/error"));
    app.UseHsts();
}

app.UseWhen(ctx => !IsApi(ctx), pages => pages.UseStatusCodePagesWithReExecute("/home/status/{0}"));
app.UseSecurityHeaders();
// Health checks stay reachable over plain http on loopback (deploy health gate, docker checks).
app.UseWhen(ctx => !ctx.Request.Path.StartsWithSegments("/healthz"), web => web.UseHttpsRedirection());
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapHealthChecks("/healthz");
app.MapControllerRoute(
        name: "default",
        pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

await DatabaseInitializer.InitializeAsync(app.Services);
if (isImport)
{
    Environment.ExitCode = await LegacyImportCommand.RunAsync(app.Services, args, Console.Out);
    return;
}

await app.RunAsync();

static bool IsApi(HttpContext ctx) => ctx.Request.Path.StartsWithSegments("/api");

static CookieSecurePolicy CookiePolicy(IConfiguration config) =>
    config.GetValue("Security:RequireSecureCookies", true) ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;

static Task ApiAwareRedirect(Microsoft.AspNetCore.Authentication.RedirectContext<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions> ctx, int statusCode)
{
    if (ctx.Request.Path.StartsWithSegments("/api"))
    {
        ctx.Response.StatusCode = statusCode;
        return Task.CompletedTask;
    }

    ctx.Response.Redirect(ctx.RedirectUri);
    return Task.CompletedTask;
}

public partial class Program;
