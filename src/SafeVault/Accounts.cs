using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SafeVault;

public static class Accounts
{
    public static void MapAccounts(this WebApplication app)
    {
        app.MapPost("/submit", Register).AllowAnonymous().RequireRateLimiting("accounts");
        app.MapPost("/api/login", Authenticate).AllowAnonymous().RequireRateLimiting("accounts");
        app.MapPost("/api/refresh", async (RefreshRequest body, Sessions sessions) =>
            await sessions.Rotate(body.RefreshToken) is { } tokens ? Results.Ok(tokens) : Results.Unauthorized())
            .AllowAnonymous().RequireRateLimiting("accounts");
        app.MapPost("/api/logout", async (RefreshRequest body, Sessions sessions) =>
        {
            await sessions.Close(body.RefreshToken);
            return Results.NoContent();
        }).AllowAnonymous().RequireRateLimiting("accounts");
        app.MapGet("/api/me", (ClaimsPrincipal caller) => Results.Ok(new
        {
            id = caller.FindFirstValue("sub"), roles = caller.FindAll("role").Select(c => c.Value)
        })).RequireAuthorization();
        app.MapGet("/api/admin", async (VaultDb db) => Results.Ok(new { accounts = await db.Users.CountAsync() }))
            .RequireAuthorization("AdminOnly");
    }

    private static async Task<IResult> Register(Registration input, UserManager<IdentityUser> users, VaultDb db)
    {
        if (!Fields.Username(input.Username) || !Fields.Email(input.Email) || !Fields.Password(input.Password))
            return Results.BadRequest(new { error = "Check the username, email and password requirements." });
        await using var tx = await db.Database.BeginTransactionAsync();
        var user = new IdentityUser { UserName = input.Username, Email = input.Email };
        try
        {
            var created = await users.CreateAsync(user, input.Password!);
            if (!created.Succeeded)
                return Results.BadRequest(new { error = "Registration could not be completed." });
            if (!(await users.AddToRoleAsync(user, "User")).Succeeded)
                throw new InvalidOperationException("Unable to assign the default role.");
            await tx.CommitAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 })
        {
            return Results.BadRequest(new { error = "Registration could not be completed." });
        }
        return Results.StatusCode(StatusCodes.Status201Created);
    }

    private static async Task<IResult> Authenticate(Login input, UserManager<IdentityUser> users,
        SignInManager<IdentityUser> signIn, Sessions sessions)
    {
        if (!Fields.Username(input.Username) || input.Password is not { Length: >= 1 and <= 128 })
            return Results.Unauthorized();
        var user = await users.FindByNameAsync(input.Username!);
        if (user is null || await users.GetTwoFactorEnabledAsync(user)) return Results.Unauthorized();
        var check = await signIn.CheckPasswordSignInAsync(user, input.Password!, lockoutOnFailure: true);
        return check.Succeeded ? Results.Ok(await sessions.Open(user)) : Results.Unauthorized();
    }

    public static async Task Prepare(VaultDb db, RoleManager<IdentityRole> roles)
    {
        await db.Database.EnsureCreatedAsync();
        foreach (var name in new[] { "User", "Admin" })
            if (!await roles.RoleExistsAsync(name) && !(await roles.CreateAsync(new IdentityRole(name))).Succeeded)
                throw new InvalidOperationException("Unable to create the required roles.");
    }
}
