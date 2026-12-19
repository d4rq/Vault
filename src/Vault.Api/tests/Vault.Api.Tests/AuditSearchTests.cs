using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Vault.Api.Contracts.Responses.Access;
using Vault.Api.Contracts.Responses.System;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Data.Sqlite;
using Xunit;

namespace Vault.Api.Tests;

public sealed partial class AccessApiTests
{
    [Fact]
    public async Task AuditFiltersBeforePagingAndCursorIgnoresNewerEvents()
    {
        var directory = Directory.CreateTempSubdirectory("vault-audit-search-");
        const string audit = "/v1/sys/audit";
        const string kv = "/v1/secrets/kv";
        try
        {
            var connectionString = $"Data Source={Path.Combine(directory.FullName, "vault.db")};Pooling=False";
            using var host = new VaultHost(connectionString);
            using var client = Start(host, out var startup);
            var initialized = await Send(client, "POST", "/v1/sys/init", 200, new { shares = 3, threshold = 2 },
                header: ("X-Vault-Bootstrap-Token", BootstrapToken(startup, "Vault bootstrap token")));
            await Unseal(client, JsonSerializer.Deserialize<PostInitResponse>(initialized, JsonSerializerOptions.Web)!.UnsealShares);
            var admin = UserToken(await Send(client, "POST", "/v1/sys/bootstrap-admin", 201,
                header: ("X-Vault-Admin-Bootstrap-Token", BootstrapToken(startup, "Vault admin bootstrap token"))));
            var reader = UserToken(await Send(client, "POST", "/v1/sys/users/reader", 201, token: admin));
            for (var i = 1; i <= 5; i++) await Send(client, "GET", $"{kv}/scope/item{i}", 404, token: admin);
            await Send(client, "GET", $"{kv}/other/missing", 404, token: admin);
            await Send(client, "PUT", $"{kv}/scope/missing", 404, new { data = new { } }, admin);
            await Send(client, "POST", $"{kv}/scope/existing", 201, new { data = new { } }, admin);
            await Send(client, "GET", $"{kv}/scope/existing", 200, token: admin);
            await Send(client, "GET", $"{kv}/scope/item5", 403, token: reader);

            async Task<GetAuditResponse> Search(string query) => JsonSerializer.Deserialize<GetAuditResponse>(
                await Send(client, "GET", audit + "?" + query, 200, token: admin), JsonSerializerOptions.Web)!;

            const string filters = "subject=user%2Fadmin&method=get&path=%2Fscope%2F&statusCode=404&limit=2";
            await Send(client, "GET", $"{audit}?{filters}", 401);
            await Send(client, "GET", $"{audit}?{filters}", 403, token: reader);
            var first = await Search(filters);
            Assert.Equal(new[] { $"{kv}/scope/item5", $"{kv}/scope/item4" }, first.Events.Select(x => x.Path));
            Assert.NotNull(first.NextBefore);
            Assert.NotNull(first.Through);

            await Send(client, "GET", $"{kv}/scope/newer", 404, token: admin);
            var second = await Search($"{filters}&before={first.NextBefore}&through={first.Through}");
            Assert.Equal(new[] { $"{kv}/scope/item3", $"{kv}/scope/item2" }, second.Events.Select(x => x.Path));
            Assert.NotNull(second.NextBefore);
            var third = await Search($"{filters}&before={second.NextBefore}&through={second.Through}");
            Assert.Equal($"{kv}/scope/item1", Assert.Single(third.Events).Path);
            Assert.Null(third.NextBefore);
            Assert.Equal(first.Through, third.Through);
            var back = await Search($"{filters}&through={first.Through}");
            Assert.Equal(first.Events.Select(x => x.RequestId), back.Events.Select(x => x.RequestId));
            Assert.Equal($"{kv}/scope/newer", (await Search(filters)).Events[0].Path);

            var readerEvent = Assert.Single((await Search("subject=reader&path=%2Fscope%2F&statusCode=403")).Events);
            Assert.Equal("reader", readerEvent.SubjectName);
            var unscoped = await Search("method=GET&path=%2Fscope%2F&statusCode=403");
            Assert.Equal(readerEvent.RequestId, Assert.Single(unscoped.Events).RequestId);
            Assert.Empty((await Search("path=%25")).Events);

            // Pin the three event timestamps to exercise inclusive/exclusive boundaries with subsecond precision.
            await using (var db = new SqliteConnection(connectionString))
            {
                await db.OpenAsync();
                await using var update = db.CreateCommand();
                update.CommandText = "UPDATE AuditEvents SET Time = $time WHERE Path = $path AND StatusCode = 404";
                var time = update.Parameters.AddWithValue("$time", DateTimeOffset.UtcNow);
                var path = update.Parameters.AddWithValue("$path", "");
                var instant = new DateTimeOffset(2024, 6, 1, 12, 0, 0, TimeSpan.Zero);
                for (var i = 1; i <= 3; i++)
                {
                    time.Value = instant.AddMilliseconds(i - 2);
                    path.Value = $"{kv}/scope/item{i}";
                    Assert.Equal(1, await update.ExecuteNonQueryAsync());
                }
            }
            var dated = await Search($"{filters}&from=2024-06-01T15:00:00%2B03:00&to=2024-06-01T12:00:00.001Z");
            Assert.Equal($"{kv}/scope/item2", Assert.Single(dated.Events).Path);
            Assert.Null(dated.NextBefore);
            Assert.Equal(new[] { $"{kv}/scope/item2", $"{kv}/scope/item1" }, (await Search($"{filters}&to=2024-06-01T12:00:00.001Z")).Events.Select(x => x.Path));
            foreach (var invalid in new[] { "before=0", "before=abc", "through=0", "through=abc", "limit=501", "statusCode=600", "subject=user%2Fbad%2Fname", "method=G%20ET", "from=today", "from=2024-06-02T00:00:00Z&to=2024-06-01T00:00:00Z" })
                await Send(client, "GET", $"{audit}?{invalid}", 400, token: admin);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task AuditRetentionDeletesOneBatchAndPreservesFreshEventsAndCursorOrder()
    {
        using var directory = new TestDirectory();
        var connection = directory.Connection("audit-retention");
        var clock = new TestClock();
        using var host = new VaultHost(connection, clock);
        using var client = Start(host, out _);
        using var scope = host.Services.CreateScope();
        var journal = scope.ServiceProvider.GetRequiredService<IRequestJournal>();
        var cleanup = host.Services.GetRequiredService<SqliteAuditRetention>();
        var cutoff = clock.GetUtcNow().AddDays(-10);
        for (var i = 1; i <= 5; i++)
            journal.Append(new(cutoff.AddSeconds(i - 4), null, null, "GET", "/test/retention", 200, $"event{i}"));
        var query = new AuditQuery(1, null, null, null, null, null, "/test/retention", null, null, null);
        var first = journal.Search(query);
        Assert.Equal("event5", Assert.Single(first.Events).RequestId);
        Assert.Equal(2, await cleanup.RunBatchAsync(TimeSpan.FromDays(10), 2));
        var remaining = journal.Search(query with { Limit = 10, Before = first.NextBefore, Through = first.Through });
        Assert.Equal(new[] { "event4", "event3" }, remaining.Events.Select(entry => entry.RequestId));
        Assert.Equal(1, await cleanup.RunBatchAsync(TimeSpan.FromDays(10), 2));
        Assert.Equal(0, await cleanup.RunBatchAsync(TimeSpan.FromDays(10), 2));
        Assert.Equal(new[] { "event5", "event4" }, journal.Search(query with { Limit = 10 }).Events.Select(entry => entry.RequestId));
    }
}
