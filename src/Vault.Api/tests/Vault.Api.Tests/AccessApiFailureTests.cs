using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Vault.Api.Contracts.Responses.Access;
using Vault.Api.Contracts.Responses.System;
using Xunit;

namespace Vault.Api.Tests;

public sealed partial class AccessApiTests
{
    [Fact]
    public Task FailedAuditRollsBackKvWritesAndDestruction() => WithInitializedVault(async (client, admin, _, connection) =>
    {
        const string path = "/v1/secrets/kv/team/atomic";
        const string destroy = "/v1/secret-versions/kv/1/team/atomic";
        await Execute(connection, """
            CREATE TRIGGER RejectKvAudit BEFORE INSERT ON AuditEvents
            WHEN NEW.Method IN ('POST', 'PUT', 'DELETE') AND
                 NEW.Path IN ('/v1/secrets/kv/team/atomic', '/v1/secret-versions/kv/1/team/atomic')
            BEGIN SELECT RAISE(ABORT, 'forced audit failure'); END;
            """);

        const string original = "original-value";
        const string uncommitted = "not-committed-value";
        var body = await Send(client, "POST", path, 500, new { data = new { value = uncommitted }, cas = 0 }, admin);
        AssertNoSecret(uncommitted, body);
        await Send(client, "GET", path, 404, token: admin);
        await Execute(connection, "DROP TRIGGER RejectKvAudit;");
        await Send(client, "POST", path, 201, new { data = new { value = original }, cas = 0 }, admin,
            expectedVersionHeader: "1");

        await Execute(connection, """
            CREATE TRIGGER RejectKvAudit BEFORE INSERT ON AuditEvents
            WHEN NEW.Method IN ('PUT', 'DELETE')
            BEGIN SELECT RAISE(ABORT, 'forced audit failure'); END;
            """);
        await Send(client, "PUT", path, 500, new { data = new { value = uncommitted }, cas = 1 }, admin);
        await Send(client, "DELETE", destroy, 500, token: admin);
        await Send(client, "GET", path + "?version=2", 404, token: admin);
        AssertSecretMatches(original, SecretValue(await Send(client, "GET", path + "?version=1", 200, token: admin)));
        await Execute(connection, "DROP TRIGGER RejectKvAudit;");
        await Send(client, "PUT", path, 204, new { data = new { value = "committed" }, cas = 1 }, admin,
            expectedVersionHeader: "2");
    });

    [Fact]
    public Task FailedRecoveryAuditDoesNotInvalidateCurrentAdminToken() => WithInitializedVault(async (client, admin, shares, connection) =>
    {
        const string recover = "/v1/sys/generate-root";
        const string audit = "/v1/sys/audit";
        await Execute(connection, """
            CREATE TRIGGER RejectRecoveryAudit BEFORE INSERT ON AuditEvents
            WHEN NEW.Path = '/v1/sys/generate-root'
            BEGIN SELECT RAISE(ABORT, 'forced audit failure'); END;
            """);
        var request = new { shares = shares.Take(2).ToArray() };
        var body = await Send(client, "POST", recover, 500, request);
        AssertNoSecret("\"token\"", body);
        Assert.All(shares, share => AssertNoSecret(share, body));
        await Send(client, "GET", audit, 200, token: admin);
        await Execute(connection, "DROP TRIGGER RejectRecoveryAudit;");
        var recovered = UserToken(await Send(client, "POST", recover, 200, request));
        await Send(client, "GET", audit, 401, token: admin);
        await Send(client, "GET", audit, 200, token: recovered);
    });

    [Fact]
    public Task CiphertextMovedBetweenPathsOrVersionsCannotBeRead() => WithInitializedVault(async (client, admin, _, connection) =>
    {
        const string source = "/v1/secrets/kv/team/source";
        const string target = "/v1/secrets/kv/team/target";
        const string sourceValue = "source-only-value";
        await Send(client, "POST", source, 201, new { data = new { value = "first-source" } }, admin);
        await Send(client, "PUT", source, 204, new { data = new { value = sourceValue } }, admin);
        await Send(client, "POST", target, 201, new { data = new { value = "first-target" } }, admin);
        await Send(client, "PUT", target, 204, new { data = new { value = "second-target" } }, admin);
        await Send(client, "PUT", target, 204, new { data = new { value = "third-target" } }, admin);
        await Execute(connection, """
            UPDATE KvSecretVersions SET Ciphertext = (SELECT Ciphertext FROM KvSecretVersions
                WHERE Path = 'team/source' AND Version = 2)
            WHERE Path = 'team/target' AND Version = 2;
            """);
        AssertNoSecret(sourceValue, await Send(client, "GET", target + "?version=2", 500, token: admin));
        await Execute(connection, """
            UPDATE KvSecretVersions SET Ciphertext = (SELECT Ciphertext FROM KvSecretVersions
                WHERE Path = 'team/target' AND Version = 3)
            WHERE Path = 'team/target' AND Version = 2;
            """);
        AssertNoSecret("third-target", await Send(client, "GET", target + "?version=2", 500, token: admin));
        AssertSecretMatches(sourceValue, SecretValue(await Send(client, "GET", source + "?version=2", 200, token: admin)));
        AssertSecretMatches("third-target", SecretValue(await Send(client, "GET", target + "?version=3", 200, token: admin)));
    });

    [Fact]
    public Task MalformedRequestsAreRejectedAndAuditDoesNotRecordPayloadOrQuery() => WithInitializedVault(async (client, admin, _, _) =>
    {
        const string path = "/v1/secrets/kv/team/invalid";
        const string marker = "do-not-log-this-marker";
        using (var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent($$"""{"data":{"value":"{{marker}}"},"cas": """, Encoding.UTF8, "application/json")
        })
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admin);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            AssertNoSecret(marker, await response.Content.ReadAsStringAsync());
        }

        await Send(client, "POST", path, 400, new { data = new[] { marker } }, admin);
        await Send(client, "POST", path, 400, new { data = new { value = marker }, cas = -1 }, admin);
        await Send(client, "GET", path + "?version=0", 400, token: admin);
        await Send(client, "GET", path + "?version=" + marker, 400, token: admin);
        await Send(client, "GET", path, 401, token: "unknown." + marker);
        await Send(client, "GET", path, 404, token: admin);
        var audit = await Send(client, "GET", "/v1/sys/audit", 200, token: admin);
        AssertNoSecret(marker, audit);
        var events = JsonSerializer.Deserialize<GetAuditResponse>(audit, JsonSerializerOptions.Web)!.Events;
        Assert.Equal(5, events.Count(x => x.Path == path && x.SubjectName == "admin" && x.StatusCode == 400));
        Assert.Contains(events, x => x.Path == path && x.SubjectName is null && x.StatusCode == 401);
    });

    private static async Task WithInitializedVault(Func<HttpClient, string, IReadOnlyList<string>, string, Task> run,
        TimeProvider? clock = null, Action<IServiceCollection>? configure = null)
    {
        var directory = Directory.CreateTempSubdirectory("vault-api-verification-");
        var connectionString = $"Data Source={Path.Combine(directory.FullName, "vault.db")};Pooling=False;Default Timeout=5";
        try
        {
            using var host = new VaultHost(connectionString, clock, configure);
            using var client = Start(host, out var startup);
            var initialized = await Send(client, "POST", "/v1/sys/init", 200, new { shares = 3, threshold = 2 },
                header: ("X-Vault-Bootstrap-Token", BootstrapToken(startup, "Vault bootstrap token")));
            var shares = JsonSerializer.Deserialize<PostInitResponse>(initialized, JsonSerializerOptions.Web)!.UnsealShares;
            await Unseal(client, shares);
            var response = await Send(client, "POST", "/v1/sys/bootstrap-admin", 201,
                header: ("X-Vault-Admin-Bootstrap-Token", BootstrapToken(startup, "Vault admin bootstrap token")));
            await run(client, UserToken(response), shares, connectionString);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
