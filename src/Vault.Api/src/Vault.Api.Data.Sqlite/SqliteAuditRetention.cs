using Microsoft.EntityFrameworkCore;

namespace Vault.Api.Data.Sqlite;

public sealed class SqliteAuditRetention(IDbContextFactory<VaultDbContext> factory, TimeProvider clock)
{
    public async Task<int> RunBatchAsync(TimeSpan retention, int batchSize, CancellationToken cancellationToken = default)
    {
        var cutoff = clock.GetUtcNow().ToUniversalTime() - retention;
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        // Same UTC encoding as the journal. One statement atomically deletes one bounded batch.
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM AuditEvents WHERE Id IN (
                SELECT Id FROM AuditEvents WHERE Time < {cutoff}
                ORDER BY Time, Id LIMIT {batchSize})
            """, cancellationToken);
    }
}
