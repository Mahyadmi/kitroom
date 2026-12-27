using System.Threading.RateLimiting;
using Kitroom;
using Kitroom.Data;
using Kitroom.Features;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
if (config["PORT"] is { Length: > 0 } port) builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

builder.Services.AddSingleton(NpgsqlDataSource.Create(Database.ConnectionString(
    config["DATABASE_URL"] ?? "Host=localhost;Username=kitroom;Password=kitroom;Database=kitroom")));
builder.Services.AddSingleton<Database>();
builder.Services.AddSingleton(new AppSettings(config.GetValue("DEMO", false), config["HELPDESK_URL"] ?? ""));
builder.Services.AddDataProtection().SetApplicationName("Kitroom");
builder.Services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(p =>
    new ConfigureOptions<KeyManagementOptions>(o => o.XmlRepository = new PostgresKeyStore(p.GetRequiredService<Database>())));

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "kitroom";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.ExpireTimeSpan = TimeSpan.FromHours(12);
    o.SlidingExpiration = true;
    o.Events.OnValidatePrincipal = Security.Validate;
});
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    var perMinute = config.GetValue("SIGN_IN_LIMIT", 20);
    o.AddPolicy("sign-in", c => RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress?.ToString() ?? "",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1) }));
    o.OnRejected = async (c, _) => await c.HttpContext.Response.WriteAsJsonAsync(new { error = "Too many tries. Wait a minute, then try again." });
});
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    // The host's proxy ends HTTPS and passes the real scheme and address on. Only the last hop is trusted.
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});
if (config.GetValue("DEMO", false)) builder.Services.AddHostedService<DemoResetter>();

var app = builder.Build();
var db = app.Services.GetRequiredService<Database>();
await Migrator.Run(db);
await Startup.FirstAccount(db, config);

app.UseForwardedHeaders();
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers.ContentSecurityPolicy = "default-src 'self'; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; font-src https://fonts.gstatic.com; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    headers.XContentTypeOptions = "nosniff";
    headers["Referrer-Policy"] = "same-origin";
    if (context.Request.Path.StartsWithSegments("/api")) headers.CacheControl = "no-store";
    try
    {
        await next();
    }
    catch (ApiError e)
    {
        context.Response.StatusCode = e.Status;
        await context.Response.WriteAsJsonAsync(new { error = e.Message });
    }
    catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
    {
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = e.ConstraintName switch
        {
            "assets_serial_key" => "That serial number is already in the register.",
            "users_email_key" => "Someone already uses that email address.",
            "items_name_key" => "That name is already on the list.",
            _ => "That already exists.",
        } });
    }
    catch (Exception e) when (e is not BadHttpRequestException && !context.Response.HasStarted)
    {
        app.Logger.LogError(e, "Request failed: {Method} {Path}", context.Request.Method, context.Request.Path);
        context.Response.StatusCode = 500;
        await context.Response.WriteAsJsonAsync(new { error = "Something went wrong on the server. Try again." });
    }
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.Use(async (context, next) =>
{
    // Other sites cannot add this header, so they cannot make changes using someone's cookie.
    if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) && !context.Request.Headers.ContainsKey("X-Kitroom"))
        throw new ApiError(400, "This change did not come from Kitroom.");
    if (context.Items["user"] is CurrentUser { MustChange: true } && context.Request.Path.StartsWithSegments("/api")
        && context.Request.Path.Value is not ("/api/session" or "/api/password" or "/api/logout"))
        throw new ApiError(403, "Choose a new password first.");
    await next();
});

app.MapGet("/health", async () => await db.Read(s => s.Value<int>("SELECT 1")) == 1 ? "ok" : "no database");
var api = app.MapGroup("/api");
Account.Map(api);
Overview.Map(api);
Assets.Map(api);
Requests.Map(api);
People.Map(api);
Settings.Map(api);
api.MapFallback(() => { throw new ApiError(404, "Not found."); });
app.Run();

public sealed record AppSettings(bool Demo, string HelpdeskUrl);
