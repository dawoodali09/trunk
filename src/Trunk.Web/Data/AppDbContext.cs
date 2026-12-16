using Trunk.Web.Domain;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Trunk.Web.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<StoredFile> Files => Set<StoredFile>();

    public DbSet<UploadSession> UploadSessions => Set<UploadSession>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ApplicationUser>(e =>
        {
            e.Property(u => u.DisplayName).HasMaxLength(100);
        });

        builder.Entity<StoredFile>(e =>
        {
            e.ToTable("Files");
            e.HasKey(f => f.Id);
            e.Property(f => f.OwnerId).IsRequired().HasMaxLength(450);
            e.Property(f => f.DisplayName).IsRequired().HasMaxLength(255);
            e.Property(f => f.Extension).IsRequired().HasMaxLength(16);
            e.Property(f => f.ContentType).IsRequired().HasMaxLength(128);
            e.Property(f => f.StorageKey).IsRequired().HasMaxLength(64);
            e.Property(f => f.Sha256).IsRequired().HasMaxLength(64);
            e.HasIndex(f => f.StorageKey).IsUnique();
            e.HasIndex(f => new { f.OwnerId, f.UploadedUtc });
            e.HasIndex(f => f.LegacyId).IsUnique().HasFilter("[LegacyId] IS NOT NULL");
            e.Property(f => f.LegacyPath).HasMaxLength(400);
            e.HasIndex(f => f.LegacyPath);
            e.HasOne(f => f.Owner)
                .WithMany()
                .HasForeignKey(f => f.OwnerId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<UploadSession>(e =>
        {
            e.ToTable("UploadSessions");
            e.HasKey(s => s.Id);
            e.Property(s => s.OwnerId).IsRequired().HasMaxLength(450);
            e.Property(s => s.FileName).IsRequired().HasMaxLength(255);
            e.Property(s => s.Extension).IsRequired().HasMaxLength(16);
            e.HasIndex(s => s.OwnerId);
            e.HasIndex(s => s.LastActivityUtc);
            e.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(s => s.OwnerId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
