using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;

namespace SafeVault.Tests;

public partial class VaultTests
{
    [Test]
    public async Task Public_registration_cannot_assign_roles()
    {
        using var r = await anon.PostAsJsonAsync("/submit", new { username = "roletrial", email = "role@example.test", password = pass, role = "Admin" });
        Assert.That((int)r.StatusCode, Is.EqualTo(400));
        using var scope = site.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        Assert.That(await users.FindByNameAsync("roletrial"), Is.Null);
    }

    [Test]
    public async Task Identity_stores_distinct_salted_hashes_for_equal_passwords()
    {
        using var scope = site.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var a = (await users.FindByNameAsync("owner"))!;
        var b = (await users.FindByNameAsync("other"))!;
        Assert.That(a.PasswordHash, Is.Not.EqualTo(pass));
        Assert.That(a.PasswordHash, Is.Not.EqualTo(b.PasswordHash));
        Assert.That(await users.CheckPasswordAsync(a, pass), Is.True);
        Assert.That(await users.GetRolesAsync(a), Is.EquivalentTo(new[] { "User" }));
    }

    [Test]
    public async Task Admin_dashboard_enforces_401_403_200()
    {
        Assert.That((int)(await anon.GetAsync("/api/admin")).StatusCode, Is.EqualTo(401));
        Assert.That((int)(await owner.GetAsync("/api/admin")).StatusCode, Is.EqualTo(403));
        Assert.That((int)(await admin.GetAsync("/api/admin")).StatusCode, Is.EqualTo(200));
    }

    [Test]
    public async Task Private_records_are_scoped_to_owner_even_for_admin()
    {
        var record = await Save(owner, "Owner only");
        var path = "/api/records/" + record.Id;
        Assert.That((int)(await anon.GetAsync(path)).StatusCode, Is.EqualTo(401));
        Assert.That((int)(await other.GetAsync(path)).StatusCode, Is.EqualTo(404));
        Assert.That((int)(await admin.GetAsync(path)).StatusCode, Is.EqualTo(404));
        Assert.That((await owner.GetFromJsonAsync<RecordView>(path))!.Id, Is.EqualTo(record.Id));
    }

    [Test]
    public async Task Bad_credentials_return_generic_response_and_five_failures_lock_account()
    {
        await Create("lockeduser");
        var unknown = await anon.PostAsJsonAsync("/api/login", new Login("unknownuser", "incorrect"));
        Assert.That((int)unknown.StatusCode, Is.EqualTo(401));
        for (int i = 0; i < 5; i++)
        {
            using var failed = await anon.PostAsJsonAsync("/api/login", new Login("lockeduser", "incorrect"));
            Assert.That(failed.StatusCode, Is.EqualTo(unknown.StatusCode));
            Assert.That(await failed.Content.ReadAsStringAsync(), Is.EqualTo(await unknown.Content.ReadAsStringAsync()));
        }
        using var retry = await anon.PostAsJsonAsync("/api/login", new Login("lockeduser", pass));
        Assert.That((int)retry.StatusCode, Is.EqualTo(401));
    }

    [Test]
    public async Task Refresh_is_single_use_and_logout_revokes_access_and_refresh()
    {
        var first = await SignIn("other");
        var old = new RefreshRequest(first.RefreshToken);
        using var rotated = await anon.PostAsJsonAsync("/api/refresh", old);
        rotated.EnsureSuccessStatusCode();
        var next = (await rotated.Content.ReadFromJsonAsync<SessionTokens>())!;
        Assert.That(next.RefreshToken, Is.Not.EqualTo(first.RefreshToken));
        Assert.That((int)(await anon.PostAsJsonAsync("/api/refresh", old)).StatusCode, Is.EqualTo(401));
        using var live = Authenticated(next.AccessToken);
        Assert.That((int)(await live.GetAsync("/api/me")).StatusCode, Is.EqualTo(200));
        var current = new RefreshRequest(next.RefreshToken);
        Assert.That((int)(await anon.PostAsJsonAsync("/api/logout", current)).StatusCode, Is.EqualTo(204));
        Assert.That((int)(await live.GetAsync("/api/me")).StatusCode, Is.EqualTo(401));
        Assert.That((int)(await anon.PostAsJsonAsync("/api/refresh", current)).StatusCode, Is.EqualTo(401));
    }

    [Test]
    public async Task Concurrent_refresh_allows_one_rotation()
    {
        var session = await SignIn("other");
        var a = new RefreshRequest(session.RefreshToken);
        var results = await Task.WhenAll(anon.PostAsJsonAsync("/api/refresh", a), anon.PostAsJsonAsync("/api/refresh", a));
        Assert.That(results.Select(x => (int)x.StatusCode), Is.EquivalentTo(new[] { 200, 401 }));
    }

    [TestCase("expiry")]
    [TestCase("issuer")]
    [TestCase("audience")]
    [TestCase("key")]
    public async Task Bearer_handler_rejects_invalid_test_tickets(string invalid)
    {
        // The isolated fixture owns its signing keys. Each ticket uses an active test session.
        var valid = new JwtSecurityTokenHandler().ReadJwtToken((await SignIn("owner")).AccessToken);
        var key = invalid == "key" ? RandomNumberGenerator.GetBytes(32) : site.TestKey;
        var now = DateTime.UtcNow;
        var ticket = new JwtSecurityToken(invalid == "issuer" ? "OtherTestIssuer" : valid.Issuer,
            invalid == "audience" ? "OtherTestAPI" : valid.Audiences.Single(),
            [new Claim("sub", ownerId), new Claim("sid", valid.Claims.Single(c => c.Type == "sid").Value)],
            now.AddHours(-1), invalid == "expiry" ? now.AddMinutes(-5) : now.AddMinutes(5),
            new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256));
        using var client = Authenticated(new JwtSecurityTokenHandler().WriteToken(ticket));
        Assert.That((int)(await client.GetAsync("/api/me")).StatusCode, Is.EqualTo(401));
    }

    [Test]
    public async Task Cleartext_http_is_rejected()
    {
        Assert.That((int)(await anon.GetAsync("http://localhost/webform.html")).StatusCode, Is.EqualTo(400));
    }
}
