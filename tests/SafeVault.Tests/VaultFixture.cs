using System.Collections.Concurrent;
using System.Data.Common;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;

namespace SafeVault.Tests;

public sealed class VaultFactory : WebApplicationFactory<Program>
{
    public string TempDirectory { get; } = Path.Combine(Path.GetTempPath(), "safevault-tests-" + Guid.NewGuid());
    public byte[] TestKey { get; } = RandomNumberGenerator.GetBytes(32);
    public RecordQueries RecordQueries { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.ConfigureServices(services => services.AddDbContext<VaultDb>(o => o.AddInterceptors(RecordQueries)));

    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureHostConfiguration(cfg => cfg.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SigningKey"] = Convert.ToBase64String(TestKey), ["Vault:DataDirectory"] = TempDirectory
        }));
        return base.CreateHost(builder);
    }

    public HttpClient Https() => CreateClient(new WebApplicationFactoryClientOptions
        { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
}

public sealed record ObservedQuery(string Sql, IReadOnlyDictionary<string, object?> Parameters);

public sealed class RecordQueries : DbCommandInterceptor
{
    public ConcurrentQueue<ObservedQuery> Observed { get; } = new();

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains("Records", StringComparison.Ordinal) &&
            command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            Observed.Enqueue(new(command.CommandText,
                command.Parameters.Cast<DbParameter>().ToDictionary(p => p.ParameterName, p => p.Value)));
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }
}

[TestFixture]
[NonParallelizable]
public partial class VaultTests
{
    private readonly VaultFactory site = new();
    private HttpClient anon = null!, owner = null!, other = null!, admin = null!;
    private readonly string pass = "test " + Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
    private string ownerId = "";

    [OneTimeSetUp]
    public async Task Start()
    {
        anon = site.Https();
        await Create("owner"); await Create("other"); await Create("reviewer");
        using (var scope = site.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var reviewer = (await users.FindByNameAsync("reviewer"))!;
            Assert.That((await users.AddToRoleAsync(reviewer, "Admin")).Succeeded, Is.True);
            ownerId = (await users.FindByNameAsync("owner"))!.Id;
        }
        owner = Authenticated((await SignIn("owner")).AccessToken);
        other = Authenticated((await SignIn("other")).AccessToken);
        admin = Authenticated((await SignIn("reviewer")).AccessToken);
    }

    private async Task Create(string name)
    {
        using var response = await anon.PostAsJsonAsync("/submit", new Registration(name, name + "@example.test", pass));
        Assert.That((int)response.StatusCode, Is.EqualTo(201), await response.Content.ReadAsStringAsync());
    }
    private async Task<SessionTokens> SignIn(string name)
    {
        using var response = await anon.PostAsJsonAsync("/api/login", new Login(name, pass));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SessionTokens>())!;
    }
    private HttpClient Authenticated(string token)
    {
        var client = site.Https();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
    private static async Task<RecordView> Save(HttpClient client, string reference, string memo = "Lab receipt", long cents = 4230)
    {
        using var response = await client.PostAsJsonAsync("/api/records", new NewRecord(reference, cents, memo));
        Assert.That((int)response.StatusCode, Is.EqualTo(201));
        var record = (await response.Content.ReadFromJsonAsync<RecordView>())!;
        Assert.That(response.Headers.Location?.OriginalString, Is.EqualTo("/api/records/" + record.Id));
        return record;
    }

    [OneTimeTearDown]
    public void Stop()
    {
        owner?.Dispose(); other?.Dispose(); admin?.Dispose(); anon?.Dispose(); site.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(site.TempDirectory)) Directory.Delete(site.TempDirectory, true);
    }
}
