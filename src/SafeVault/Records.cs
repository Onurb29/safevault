using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SafeVault;

public sealed class RecordStore(VaultDb db, IDataProtectionProvider protection)
{
    public async Task<RecordView> Add(string owner, NewRecord input)
    {
        var id = Guid.CreateVersion7();
        var details = new RecordDetails(input.AmountCents!.Value, input.Memo!);
        db.Records.Add(new FinancialRecord { Id = id, OwnerId = owner, Reference = input.Reference!,
            ProtectedDetails = Protector(owner, id).Protect(JsonSerializer.Serialize(details)) });
        await db.SaveChangesAsync();
        return new(id, input.Reference!, details.AmountCents, details.Memo);
    }

    public async Task<RecordView?> Find(string owner, Guid id)
    {
        var record = await db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.OwnerId == owner && r.Id == id);
        return record is null ? null : Unwrap(record);
    }

    public async Task<IReadOnlyList<RecordView>> List(string owner, string? reference)
    {
        // Both paths scope the result to the authenticated subject before reading protected fields.
        IQueryable<FinancialRecord> query = reference is null
            ? db.Records.Where(r => r.OwnerId == owner)
            : db.Records.FromSqlRaw(
                "SELECT * FROM Records WHERE OwnerId = $owner AND Reference = $reference",
                new SqliteParameter("$owner", owner), new SqliteParameter("$reference", reference));
        var rows = await query.AsNoTracking().OrderByDescending(r => r.Id).Take(50).ToListAsync();
        return rows.Select(Unwrap).ToList();
    }

    private IDataProtector Protector(string owner, Guid id) =>
        protection.CreateProtector("SafeVault.FinancialRecord.v1", owner, id.ToString("D"));

    private RecordView Unwrap(FinancialRecord record)
    {
        var json = Protector(record.OwnerId, record.Id).Unprotect(record.ProtectedDetails);
        var details = JsonSerializer.Deserialize<RecordDetails>(json)
            ?? throw new InvalidDataException("Record details unavailable.");
        return new(record.Id, record.Reference, details.AmountCents, details.Memo);
    }
}

public static class RecordEndpoints
{
    public static void MapRecords(this WebApplication app)
    {
        var group = app.MapGroup("/api/records").RequireAuthorization();
        group.MapPost("", async (NewRecord input, ClaimsPrincipal caller, RecordStore records) =>
        {
            if (!Fields.Text(input.Reference, 100) || !Fields.Text(input.Memo, 500) ||
                input.AmountCents is null or < -100000000 or > 100000000)
                return Results.BadRequest(new { error = "Enter a reference, an amount in range, and a memo." });
            var created = await records.Add(caller.FindFirstValue("sub")!, input);
            return Results.Created($"/api/records/{created.Id}", created);
        });
        group.MapGet("", async (string? reference, ClaimsPrincipal caller, RecordStore records) =>
        {
            if (reference is not null && !Fields.Text(reference, 100)) return Results.BadRequest();
            return Results.Ok(await records.List(caller.FindFirstValue("sub")!, reference));
        });
        group.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal caller, RecordStore records) =>
            await records.Find(caller.FindFirstValue("sub")!, id) is { } r ? Results.Ok(r) : Results.NotFound());
    }
}
