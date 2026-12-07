using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SafeVault;

bool grantAdmin = args is ["grant-admin", _];
var builder = WebApplication.CreateBuilder(grantAdmin ? [] : args);
var dir = Path.GetFullPath(builder.Configuration["Vault:DataDirectory"] ?? "vault-data",
    builder.Environment.ContentRootPath);
if (OperatingSystem.IsWindows()) Directory.CreateDirectory(dir);
else Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
var connection = new SqliteConnectionStringBuilder
    { DataSource = Path.Combine(dir, "safevault.db"), ForeignKeys = true }.ToString();
builder.Services.AddDbContext<VaultDb>(o => o.UseSqlite(connection));
builder.Services.AddDataProtection().SetApplicationName("SafeVault")
    .PersistKeysToFileSystem(Directory.CreateDirectory(Path.Combine(dir, "keys")));
builder.Services.AddIdentityCore<IdentityUser>(o =>
{
    o.User.RequireUniqueEmail = true;
    o.Password.RequiredLength = 15;
    o.Password.RequireDigit = o.Password.RequireNonAlphanumeric = false;
    o.Password.RequireLowercase = o.Password.RequireUppercase = false;
    o.Lockout.MaxFailedAccessAttempts = 5;
    o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
}).AddRoles<IdentityRole>().AddEntityFrameworkStores<VaultDb>().AddSignInManager();
Sessions.Configure(builder.Services, builder.Configuration["Jwt:SigningKey"]);
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
    options.AddPolicy("AdminOnly", p => p.RequireAuthenticatedUser().RequireRole("Admin"));
});
builder.Services.AddScoped<RecordStore>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow);
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 16 * 1024);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("accounts", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) }));
});
var app = builder.Build();
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    await Accounts.Prepare(services.GetRequiredService<VaultDb>(), services.GetRequiredService<RoleManager<IdentityRole>>());
    if (grantAdmin)
    {
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        var user = await users.FindByIdAsync(args[1]) ?? throw new ArgumentException("Account ID not found.");
        if (!await users.IsInRoleAsync(user, "Admin") && !(await users.AddToRoleAsync(user, "Admin")).Succeeded)
            throw new InvalidOperationException("Role assignment failed.");
        Console.WriteLine("Admin role assigned. Sign in again.");
        return;
    }
}
app.UseExceptionHandler(handler => handler.Run(ctx => Results.Problem(statusCode: 500).ExecuteAsync(ctx)));
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers.ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    if (!context.Request.IsHttps) { context.Response.StatusCode = 400; return; }
    await next();
    if (context.Request.Path == "/api/login" || context.Response.StatusCode is 401 or 403)
        app.Logger.LogInformation("Access {Endpoint} {Status} {TraceId}",
            context.GetEndpoint()?.DisplayName, context.Response.StatusCode, context.TraceIdentifier);
});
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/", () => Results.Redirect("/webform.html")).AllowAnonymous();
app.MapAccounts();
app.MapRecords();
app.Run();

public partial class Program { }
