using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace SafeVault.Tests;

public partial class VaultTests
{
    [TestCase("", "u@example.test")]
    [TestCase("two names", "u@example.test")]
    [TestCase("<b>name</b>", "u@example.test")]
    [TestCase("o'brien", "u@example.test")]
    [TestCase("valid.name", "invalid")]
    [TestCase("valid.name", "User <u@example.test>")]
    public async Task Invalid_registration_fields_return_400(string name, string email)
    {
        using var r = await anon.PostAsJsonAsync("/submit", new Registration(name, email, pass));
        Assert.That((int)r.StatusCode, Is.EqualTo(400));
    }

    [TestCase(2, false)]
    [TestCase(3, true)]
    [TestCase(100, true)]
    [TestCase(101, false)]
    public void Username_length_boundaries(int size, bool ok) =>
        Assert.That(Fields.Username(new string('A', size)), Is.EqualTo(ok));

    [Test]
    public async Task TestForSQLInjection()
    {
        // Inert SQL-significant characters are ordinary reference data.
        const string label = "O'Brien; 50%_ [sample]";
        var mine = await Save(owner, label);
        await Save(other, label);
        await Save(owner, "Same prefix, different reference");
        site.RecordQueries.Observed.Clear();
        var rows = await owner.GetFromJsonAsync<RecordView[]>("/api/records?reference=" + Uri.EscapeDataString(label));
        Assert.That(rows!.Select(r => r.Id), Is.EqualTo(new[] { mine.Id }));
        var command = site.RecordQueries.Observed.Single();
        Assert.That(command.Sql, Does.Not.Contain(label));
        Assert.That(command.Parameters["$reference"], Is.EqualTo(label));
        Assert.That(command.Parameters["$owner"], Is.EqualTo(ownerId));
        var wildcard = await owner.GetFromJsonAsync<RecordView[]>("/api/records?reference=%25");
        Assert.That(wildcard, Is.Empty);
    }

    [Test]
    public async Task TestForXSS()
    {
        // Inert markup covers angle brackets, quotes and ampersands without running script.
        const string literal = "<b title='sample'>A & B</b>";
        var record = await Save(owner, "Rendering test", literal);
        using var r = await owner.GetAsync("/api/records/" + record.Id);
        Assert.That(r.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
        Assert.That(r.Headers.GetValues("X-Content-Type-Options").Single(), Is.EqualTo("nosniff"));
        Assert.That((await r.Content.ReadFromJsonAsync<RecordView>())!.Memo, Is.EqualTo(literal));
        // The browser suite separately verifies that the real UI produces a text node.
    }

    [Test]
    public async Task Amount_and_memo_are_protected_in_the_database_and_round_trip()
    {
        const string memo = "private fixture memo";
        var created = await Save(owner, "Clear reference", memo, 76543);
        using var scope = site.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VaultDb>();
        var stored = await db.Records.AsNoTracking().SingleAsync(r => r.Id == created.Id);
        Assert.That(stored.ProtectedDetails, Does.Not.Contain(memo));
        Assert.That((await owner.GetFromJsonAsync<RecordView>("/api/records/" + created.Id)), Is.EqualTo(created));
    }

    [Test]
    public async Task Invalid_financial_record_is_rejected_before_storage()
    {
        using var r = await owner.PostAsJsonAsync("/api/records", new NewRecord("Invalid amount", 100000001, "demo"));
        Assert.That((int)r.StatusCode, Is.EqualTo(400));
        Assert.That(await owner.GetFromJsonAsync<RecordView[]>("/api/records?reference=Invalid%20amount"), Is.Empty);
    }
}
