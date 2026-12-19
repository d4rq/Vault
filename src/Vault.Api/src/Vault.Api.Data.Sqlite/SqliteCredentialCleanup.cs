using Microsoft.EntityFrameworkCore;

namespace Vault.Api.Data.Sqlite;

public sealed class SqliteCredentialCleanup(IDbContextFactory<VaultDbContext> factory, TimeProvider clock)
{
    private const int BatchSize = 128;
    private static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    public async Task RunBatchAsync(CancellationToken cancellationToken = default)
    {
        var cutoff = (clock.GetUtcNow() - Retention).UtcTicks;
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM Sessions WHERE TokenHash IN (
                SELECT TokenHash FROM Sessions WHERE ExpiresAtTicks <= {cutoff}
                ORDER BY ExpiresAtTicks LIMIT {BatchSize})
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM Sessions WHERE TokenHash IN (
                SELECT TokenHash FROM Sessions WHERE RevokedAtTicks <= {cutoff}
                ORDER BY RevokedAtTicks LIMIT {BatchSize})
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM AppRoleSecretIds WHERE Accessor IN (
                SELECT Accessor FROM AppRoleSecretIds WHERE ExpiresAtTicks <= {cutoff}
                ORDER BY ExpiresAtTicks LIMIT {BatchSize})
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM AppRoleSecretIds WHERE Accessor IN (
                SELECT Accessor FROM AppRoleSecretIds WHERE RevokedAtTicks <= {cutoff}
                ORDER BY RevokedAtTicks LIMIT {BatchSize})
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
    }
}
