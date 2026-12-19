using Microsoft.EntityFrameworkCore;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;

namespace Vault.Api.Data.Sqlite;

public sealed class SqliteVaultSealStore(IDbContextFactory<VaultDbContext> factory) : IVaultSealStore, IInitSharePackageStore
{
    public VaultSeal? Load()
    {
        using var db = factory.CreateDbContext();
        var row = db.VaultSeals.AsNoTracking().SingleOrDefault();
        return row is null ? null : new VaultSeal(row.Shares, row.Threshold, row.WrappedDataKey);
    }

    public void Create(VaultSeal seal, IReadOnlyList<InitSharePackage>? packages = null)
    {
        using var db = factory.CreateDbContext();
        db.VaultSeals.Add(new VaultSealRow
        {
            Id = 1,
            Shares = seal.Shares,
            Threshold = seal.Threshold,
            WrappedDataKey = seal.WrappedDataKey
        });
        if (packages is not null)
        {
            db.AddRange(packages.Select(package => new InitSharePackageRow
            {
                RecipientId = package.RecipientId,
                RetrievalHash = package.RetrievalHash,
                AcknowledgementHash = package.AcknowledgementHash,
                Ciphertext = package.Ciphertext
            }));
        }
        // EF persists the seal and every package in the same transaction.
        db.SaveChanges();
    }

    public InitSharePackage? Find(Guid recipientId)
    {
        using var db = factory.CreateDbContext();
        return db.Set<InitSharePackageRow>().Where(row => row.RecipientId == recipientId)
            .Select(row => new InitSharePackage(row.RecipientId, row.RetrievalHash, row.AcknowledgementHash, row.Ciphertext))
            .SingleOrDefault();
    }

    public void Acknowledge(Guid recipientId)
    {
        using var db = factory.CreateDbContext();
        db.Set<InitSharePackageRow>().Where(row => row.RecipientId == recipientId && row.Ciphertext != null)
            .ExecuteUpdate(update => update.SetProperty(row => row.Ciphertext, (byte[]?)null));
    }
}

internal sealed class VaultSealRow
{
    public int Id { get; init; }
    public int Shares { get; init; }
    public int Threshold { get; init; }
    public required byte[] WrappedDataKey { get; init; }
}

internal sealed class InitSharePackageRow
{
    public Guid RecipientId { get; init; }
    public required byte[] RetrievalHash { get; init; }
    public required byte[] AcknowledgementHash { get; init; }
    public byte[]? Ciphertext { get; set; }
}
