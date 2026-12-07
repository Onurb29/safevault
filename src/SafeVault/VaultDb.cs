using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace SafeVault;

public sealed class VaultDb(DbContextOptions<VaultDb> options) : IdentityDbContext<IdentityUser>(options)
{
    public DbSet<FinancialRecord> Records => Set<FinancialRecord>();
    public DbSet<RefreshGrant> RefreshGrants => Set<RefreshGrant>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<IdentityUser>().HasIndex(x => x.NormalizedEmail).IsUnique();
        model.Entity<FinancialRecord>().HasIndex(x => new { x.OwnerId, x.Reference });
        model.Entity<FinancialRecord>().HasOne<IdentityUser>().WithMany()
            .HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Cascade);
        model.Entity<RefreshGrant>().HasKey(x => x.Digest);
        model.Entity<RefreshGrant>().HasIndex(x => x.ExpiresAt);
        model.Entity<RefreshGrant>().HasIndex(x => x.SessionId).IsUnique();
        model.Entity<RefreshGrant>().HasOne<IdentityUser>().WithMany()
            .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class FinancialRecord
{
    public Guid Id { get; set; }
    public required string OwnerId { get; set; }
    public required string Reference { get; set; }
    public required string ProtectedDetails { get; set; }
}

public sealed class RefreshGrant
{
    public required string Digest { get; set; }
    public required string SessionId { get; set; }
    public required string UserId { get; set; }
    public required string SecurityStamp { get; set; }
    public long ExpiresAt { get; set; }
}
