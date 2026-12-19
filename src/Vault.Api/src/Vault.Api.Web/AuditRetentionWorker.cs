using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Vault.Api.Data.Sqlite;

namespace Vault.Api.Web;

internal sealed class AuditRetentionOptions
{
    public int RetentionDays { get; set; }
    public int BatchSize { get; set; } = 500;
    public int IntervalSeconds { get; set; } = 60;
}

internal sealed class AuditRetentionWorker(SqliteAuditRetention retention, IOptions<AuditRetentionOptions> options,
    TimeProvider clock, ILogger<AuditRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (settings.RetentionDays == 0) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.IntervalSeconds), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await retention.RunBatchAsync(TimeSpan.FromDays(settings.RetentionDays), settings.BatchSize, stoppingToken);
            }
            catch (SqliteException exception)
            {
                logger.LogWarning("Audit retention failed (SQLite error {ErrorCode}).", exception.SqliteErrorCode);
            }
        }
    }
}
