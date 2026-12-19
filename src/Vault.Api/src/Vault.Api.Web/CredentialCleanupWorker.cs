using Microsoft.Data.Sqlite;
using Vault.Api.Data.Sqlite;

namespace Vault.Api.Web;

internal sealed class CredentialCleanupWorker(SqliteCredentialCleanup cleanup, TimeProvider clock,
    ILogger<CredentialCleanupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await cleanup.RunBatchAsync(stoppingToken);
            }
            catch (SqliteException exception)
            {
                logger.LogWarning("Credential cleanup failed (SQLite error {ErrorCode}).", exception.SqliteErrorCode);
            }
        }
    }
}
