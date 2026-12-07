using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace SafeVault;

public sealed class Sessions(VaultDb db, UserManager<IdentityUser> users,
    SignInManager<IdentityUser> signIn, SigningCredentials credentials, TimeProvider clock)
{
    private const string Issuer = "SafeVault.LocalIssuer";
    private const string Audience = "SafeVault.API";
    private const int AccessSeconds = 600;

    public static void Configure(IServiceCollection services, string? encodedKey)
    {
        if (string.IsNullOrWhiteSpace(encodedKey))
            throw new InvalidOperationException("Configure Jwt:SigningKey with a random Base64 key. See README.");
        var key = new SymmetricSecurityKey(Convert.FromBase64String(encodedKey));
        if (key.KeySize < 256) throw new InvalidOperationException("Jwt:SigningKey requires at least 32 random bytes.");
        services.AddSingleton(new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<Sessions>();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
        {
            o.MapInboundClaims = false;
            o.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true, IssuerSigningKey = key,
                ValidateIssuer = true, ValidIssuer = Issuer, ValidateAudience = true, ValidAudience = Audience,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero, NameClaimType = "sub", RoleClaimType = "role"
            };
            o.Events = new JwtBearerEvents { OnTokenValidated = async context =>
            {
                var subject = context.Principal?.FindFirstValue("sub");
                var session = context.Principal?.FindFirstValue("sid");
                var store = context.HttpContext.RequestServices.GetRequiredService<VaultDb>();
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var active = await (from grant in store.RefreshGrants
                                    join user in store.Users on grant.UserId equals user.Id
                                    where grant.SessionId == session && grant.UserId == subject
                                        && grant.ExpiresAt > now && grant.SecurityStamp == user.SecurityStamp
                                    select grant.SessionId).AnyAsync(context.HttpContext.RequestAborted);
                if (!active) context.Fail("Inactive session.");
            } };
        });
    }

    public async Task<SessionTokens> Open(IdentityUser user)
    {
        var now = clock.GetUtcNow();
        await db.RefreshGrants.Where(g => g.ExpiresAt <= now.ToUnixTimeSeconds()).ExecuteDeleteAsync();
        return await Issue(user, Guid.NewGuid().ToString(), now, now.AddDays(1).ToUnixTimeSeconds());
    }

    public async Task<SessionTokens?> Rotate(string? token)
    {
        if (!ValidRefresh(token)) return null;
        var digest = Digest(token!);
        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync();
        var grant = await db.RefreshGrants.AsNoTracking().SingleOrDefaultAsync(g => g.Digest == digest);
        if (grant is null || grant.ExpiresAt <= now.ToUnixTimeSeconds()) return null;
        var user = await users.FindByIdAsync(grant.UserId);
        if (user is null || user.SecurityStamp != grant.SecurityStamp || await users.IsLockedOutAsync(user)
            || await users.GetTwoFactorEnabledAsync(user) || !await signIn.CanSignInAsync(user)) return null;
        if (await db.RefreshGrants.Where(g => g.Digest == digest).ExecuteDeleteAsync() != 1) return null;
        var next = await Issue(user, grant.SessionId, now, grant.ExpiresAt);
        await tx.CommitAsync();
        return next;
    }

    public async Task Close(string? token)
    {
        if (!ValidRefresh(token)) return;
        var digest = Digest(token!);
        await db.RefreshGrants.Where(g => g.Digest == digest).ExecuteDeleteAsync();
    }

    private async Task<SessionTokens> Issue(IdentityUser user, string sessionId, DateTimeOffset now, long refreshExpiry)
    {
        var claims = new List<Claim> { new("sub", user.Id), new("sid", sessionId), new("jti", Guid.NewGuid().ToString()) };
        claims.AddRange((await users.GetRolesAsync(user)).Select(role => new Claim("role", role)));
        var jwt = new JwtSecurityToken(Issuer, Audience, claims, now.UtcDateTime,
            now.AddSeconds(AccessSeconds).UtcDateTime, credentials);
        var refresh = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        db.RefreshGrants.Add(new RefreshGrant { Digest = Digest(refresh), UserId = user.Id, SessionId = sessionId,
            SecurityStamp = (await users.GetSecurityStampAsync(user)), ExpiresAt = refreshExpiry });
        await db.SaveChangesAsync();
        return new SessionTokens(new JwtSecurityTokenHandler().WriteToken(jwt), refresh, AccessSeconds);
    }

    private static bool ValidRefresh(string? value) => value is { Length: 43 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    private static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
}
