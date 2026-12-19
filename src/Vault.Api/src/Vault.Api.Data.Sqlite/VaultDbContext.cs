using Microsoft.EntityFrameworkCore;

namespace Vault.Api.Data.Sqlite;

public sealed class VaultDbContext(DbContextOptions<VaultDbContext> options) : DbContext(options)
{
    internal DbSet<VaultSealRow> VaultSeals => Set<VaultSealRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var seal = modelBuilder.Entity<VaultSealRow>();
        seal.ToTable("VaultSeal", table =>
        {
            table.HasCheckConstraint("CK_VaultSeal_Singleton", "Id = 1");
            table.HasCheckConstraint("CK_VaultSeal_Parameters", "Threshold >= 1 AND Threshold <= Shares AND Shares <= 255");
        });
        seal.HasKey(row => row.Id);
        seal.Property(row => row.Id).ValueGeneratedNever();
        seal.Property(row => row.WrappedDataKey).IsRequired();

        modelBuilder.Entity<SubjectRow>(entity =>
        {
            entity.ToTable("Subjects");
            entity.HasKey(row => new { row.Type, row.Name });
            entity.HasIndex(row => row.Administrator).IsUnique().HasFilter("Administrator = 1");
            entity.Property(row => row.Enabled).HasDefaultValue(true);
            entity.Property(row => row.MetadataJson).HasDefaultValue("{}");
        });
        modelBuilder.Entity<SessionRow>(entity =>
        {
            entity.ToTable("Sessions").HasKey(row => row.TokenHash);
            entity.HasIndex(row => row.ExpiresAtTicks);
            entity.HasIndex(row => row.RevokedAtTicks);
            entity.HasOne<SubjectRow>().WithMany().HasForeignKey(row => new { row.SubjectType, row.SubjectName });
        });
        modelBuilder.Entity<AppRoleRow>(entity =>
        {
            entity.ToTable("AppRoles").HasKey(row => row.Name);
            entity.HasIndex(row => row.RoleId).IsUnique();
            entity.HasOne<SubjectRow>().WithMany().HasForeignKey(row => new { row.SubjectType, row.Name });
        });
        modelBuilder.Entity<SecretIdRow>(entity =>
        {
            entity.ToTable("AppRoleSecretIds").HasKey(row => row.Accessor);
            entity.HasIndex(row => row.ExpiresAtTicks);
            entity.HasIndex(row => row.RevokedAtTicks);
            entity.HasIndex(row => row.Hash).IsUnique();
            entity.HasOne<AppRoleRow>().WithMany().HasForeignKey(row => row.RoleName);
        });
        modelBuilder.Entity<RoleRow>(entity =>
        {
            entity.ToTable("Roles").HasKey(row => row.Name);
            entity.Property(row => row.Description).HasDefaultValue("");
        });
        modelBuilder.Entity<PolicyRow>().ToTable("Policies").HasKey(row => row.Name);
        modelBuilder.Entity<RolePolicyRow>(entity =>
        {
            entity.ToTable("RolePolicies");
            entity.HasKey(row => new { row.Role, row.Policy });
            entity.HasOne<RoleRow>().WithMany().HasForeignKey(row => row.Role);
            entity.HasOne<PolicyRow>().WithMany().HasForeignKey(row => row.Policy);
        });
        modelBuilder.Entity<SubjectRoleRow>(entity =>
        {
            entity.ToTable("SubjectRoles");
            entity.HasKey(row => new { row.Type, row.Name, row.Role });
            entity.HasOne<SubjectRow>().WithMany().HasForeignKey(row => new { row.Type, row.Name });
            entity.HasOne<RoleRow>().WithMany().HasForeignKey(row => row.Role);
        });
        modelBuilder.Entity<KvVersionRow>(entity =>
        {
            entity.ToTable("KvSecretVersions", table =>
            {
                table.HasCheckConstraint("CK_KvSecretVersions_Version", "Version > 0");
                table.HasCheckConstraint("CK_KvSecretVersions_Ciphertext",
                    "(DestroyedAt IS NULL AND Ciphertext IS NOT NULL) OR (DestroyedAt IS NOT NULL AND Ciphertext IS NULL)");
            });
            entity.HasKey(row => new { row.Path, row.Version });
        });
        modelBuilder.Entity<KvCurrentVersionRow>(entity =>
        {
            entity.ToTable("KvCurrentVersions").HasKey(row => row.Path);
            entity.HasOne<KvVersionRow>().WithMany().HasForeignKey(row => new { row.Path, row.Version });
        });
        modelBuilder.Entity<InitSharePackageRow>().ToTable("InitSharePackages").HasKey(row => row.RecipientId);
        modelBuilder.Entity<AuditRow>(entity =>
        {
            entity.ToTable("AuditEvents").HasKey(row => row.Id);
            entity.HasIndex(row => row.Time);
        });
    }
}
