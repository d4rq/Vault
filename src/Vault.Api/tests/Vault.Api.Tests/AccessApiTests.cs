using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Vault.Api.Data.Sqlite;
using Vault.Api.Contracts.Responses.Access;
using Vault.Api.Contracts.Responses.System;
using Xunit;
using Vault.Api.Infrastructure.Services.Cryptography;

namespace Vault.Api.Tests;

public sealed partial class AccessApiTests
{
    [Fact]
    public async Task AclKvAndAuditPersistAcrossRestart()
    {
        var directory = Directory.CreateTempSubdirectory("vault-api-test-");
        var connectionString = $"Data Source={Path.Combine(directory.FullName, "vault.db")};Pooling=False";
        const string path = "/v1/secrets/kv/team/item";
        const string marker = "plaintext-not-for-storage-or-audit";
        try
        {
            using var first = new VaultHost(connectionString);
            using var client = Start(first, out var startup);
            var init = BootstrapToken(startup, "Vault bootstrap token");
            var setup = BootstrapToken(startup, "Vault admin bootstrap token");
            await Send(client, "POST", "/v1/sys/bootstrap-admin", 503, header: ("X-Vault-Admin-Bootstrap-Token", setup));
            var initialized = await Send(client, "POST", "/v1/sys/init", 200, new { shares = 3, threshold = 2 },
                header: ("X-Vault-Bootstrap-Token", init));
            var shares = JsonSerializer.Deserialize<PostInitResponse>(initialized, JsonSerializerOptions.Web)!.UnsealShares;
            await Unseal(client, shares);
            await Send(client, "POST", "/v1/sys/bootstrap-admin", 403);
            var admin = UserToken(await Send(client, "POST", "/v1/sys/bootstrap-admin", 201,
                header: ("X-Vault-Admin-Bootstrap-Token", setup)));
            await Send(client, "POST", "/v1/sys/bootstrap-admin", 409, header: ("X-Vault-Admin-Bootstrap-Token", setup));

            var user = UserToken(await Send(client, "POST", "/v1/sys/users/alice", 201, token: admin));
            await Send(client, "POST", "/v1/sys/roles/team", 403, token: user);
            await Send(client, "GET", path, 401);
            await Send(client, "GET", path, 403, token: user);
            await Send(client, "POST", "/v1/sys/roles/team", 201, token: admin);
            await SetPolicy(client, admin, "list", "create", "read");
            await Send(client, "PUT", "/v1/sys/roles/team/policies/team", 204, token: admin);
            await Send(client, "PUT", "/v1/sys/subjects/user/alice/roles/team", 204, token: admin);

            await Send(client, "POST", "/v1/secrets/kv/team-other/item", 403, new { data = new { secret = marker } }, user);
            await Send(client, "POST", path, 201, new { data = new { secret = marker } }, user);
            await Send(client, "POST", path, 409, new { data = new { secret = "duplicate" } }, user);
            await Send(client, "PUT", path, 403, new { data = new { secret = "changed" } }, user);
            await Send(client, "DELETE", path, 403, token: user);
            var listed = await Send(client, "LIST", "/v1/secrets/kv/team", 200, token: user);
            Assert.Contains("\"item\"", listed);
            Assert.Equal(listed, await Send(client, "GET", "/v1/secrets/kv/team?list=true", 200, token: user));
            await Send(client, "GET", "/v1/secrets/kv?list=true", 401);
            await Send(client, "GET", "/v1/secrets/kv?list=true", 403, token: user);
            Assert.Contains("\"team/\"", await Send(client, "GET", "/v1/secrets/kv?list=true", 200, token: admin));
            AssertSecretMatches(marker, SecretValue(await Send(client, "GET", path, 200, token: user), "secret"));
            await SetPolicy(client, admin, "list", "create", "read", "update", "delete");
            await Send(client, "PUT", "/v1/secrets/kv/team/missing", 404, new { data = new { } }, user);
            await Send(client, "PUT", path, 204, new { data = new { secret = marker } }, user);
            await Send(client, "DELETE", path, 204, token: user);
            await Send(client, "GET", path, 404, token: user);
            Assert.DoesNotContain("\"item\"", await Send(client, "LIST", "/v1/secrets/kv/team", 200, token: user));

            await using (var db = new SqliteConnection(connectionString))
            {
                await db.OpenAsync();
                await using var query = db.CreateCommand();
                query.CommandText = "SELECT hex(Ciphertext), DeletedAt FROM KvSecretVersions WHERE Path = 'team/item' ORDER BY Version DESC LIMIT 1";
                await using var reader = await query.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                AssertNoSecret(Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(marker)), reader.GetString(0));
                Assert.False(reader.IsDBNull(1));
            }
            await Send(client, "POST", path, 201, new { data = new { secret = marker } }, user);
            first.Dispose();

            using var restarted = new VaultHost(connectionString);
            using var after = Start(restarted, out var secondStartup);
            Assert.True(secondStartup.Length == 0, "Restart generated unexpected bootstrap credentials.");
            await Send(after, "GET", path, 503, token: user);
            await Unseal(after, shares);
            AssertSecretMatches(marker, SecretValue(await Send(after, "GET", path, 200, token: user), "secret"));
            await Send(after, "DELETE", "/v1/sys/roles/team/policies/team", 204, token: admin);
            await Send(after, "GET", path, 403, token: user);
            await Send(after, "PUT", "/v1/sys/roles/team/policies/team", 204, token: admin);
            AssertSecretMatches(marker, SecretValue(await Send(after, "GET", path, 200, token: user), "secret"));
            await Send(after, "DELETE", "/v1/sys/subjects/user/alice/roles/team", 204, token: admin);
            await Send(after, "GET", path, 403, token: user);
            await Send(after, "GET", "/v1/sys/audit", 403, token: user);
            var audit = await Send(after, "GET", "/v1/sys/audit", 200, token: admin);
            AssertNoSecret(marker, audit);
            AssertNoSecret(init, audit);
            AssertNoSecret(setup, audit);
            AssertNoSecret(admin, audit);
            AssertNoSecret(user, audit);
            Assert.All(shares, share => AssertNoSecret(share, audit));
            var entries = JsonSerializer.Deserialize<GetAuditResponse>(audit, JsonSerializerOptions.Web)!.Events;
            Assert.Contains(entries, x => x.SubjectName == "alice" && x.Method == "DELETE" && x.Path == path && x.StatusCode == 204);
            Assert.Contains(entries, x => x.SubjectName == "alice" && x.Method == "GET" && x.Path == path && x.StatusCode == 403);
            Assert.Contains(entries, x => x.SubjectName is null && x.Path == path && x.StatusCode == 401);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task AdministratorManagesAccessAndDelegatesOnlyAuditRead()
    {
        var directory = Directory.CreateTempSubdirectory("vault-api-management-");
        var connectionString = $"Data Source={Path.Combine(directory.FullName, "vault.db")};Pooling=False";
        const string user = "/v1/sys/users/manager", role = "/v1/sys/roles/review", policy = "/v1/sys/policies/review";
        const string audit = "/v1/sys/audit", adminPath = "/v1/sys/users/admin";
        try
        {
            using var host = new VaultHost(connectionString);
            using var client = Start(host, out var startup);
            var initialized = await Send(client, "POST", "/v1/sys/init", 200, new { shares = 3, threshold = 2 },
                header: ("X-Vault-Bootstrap-Token", BootstrapToken(startup, "Vault bootstrap token")));
            await Unseal(client, JsonSerializer.Deserialize<PostInitResponse>(initialized, JsonSerializerOptions.Web)!.UnsealShares);
            var admin = UserToken(await Send(client, "POST", "/v1/sys/bootstrap-admin", 201,
                header: ("X-Vault-Admin-Bootstrap-Token", BootstrapToken(startup, "Vault admin bootstrap token"))));
            var token = UserToken(await Send(client, "POST", user, 201, token: admin));
            await Send(client, "POST", role, 201, token: admin);
            await Send(client, "PATCH", role, 204, new { description = "Audit readers" }, admin);
            await Send(client, "PATCH", user, 204, new { metadata = new { team = "ops" } }, admin);
            Assert.Contains("\"ops\"", await Send(client, "GET", user, 200, token: admin));
            Assert.Contains("\"manager\"", await Send(client, "GET", "/v1/sys/users", 200, token: admin));
            Assert.Contains("\"review\"", await Send(client, "GET", "/v1/sys/roles", 200, token: admin));
            await SetAuditPolicy("*", "sys/*");
            await Send(client, "PUT", role + "/policies/review", 204, token: admin);
            var binding = "/v1/sys/subjects/user/manager/roles/review";
            await Send(client, "PUT", binding, 204, token: admin);
            await Send(client, "GET", audit, 403, token: token);
            await SetAuditPolicy("sys/audit");
            Assert.Contains("\"review\"", await Send(client, "GET", "/v1/sys/policies", 200, token: admin));
            Assert.Contains("\"sys/audit\"", await Send(client, "GET", policy, 200, token: admin));
            Assert.Contains("\"manager\"", await Send(client, "GET", role, 200, token: admin));
            await Send(client, "GET", audit, 200, token: token);
            await Send(client, "GET", "/v1/sys/users", 403, token: token);
            await Send(client, "GET", "/v1/secrets/kv/anything", 403, token: token);

            await Send(client, "PATCH", user, 204, new { enabled = false }, admin);
            await Send(client, "GET", audit, 401, token: token);
            await Send(client, "PATCH", user, 204, new { enabled = true }, admin);
            await Send(client, "GET", audit, 200, token: token);
            var rotated = UserToken(await Send(client, "POST", user + "/token/rotate", 200, token: admin));
            await Send(client, "GET", audit, 401, token: token);
            await Send(client, "GET", audit, 200, token: rotated);
            await Send(client, "POST", user + "/token/revoke", 204, token: admin);
            await Send(client, "GET", audit, 401, token: rotated);
            Assert.Contains("\"hasToken\":false", await Send(client, "GET", user, 200, token: admin));
            token = UserToken(await Send(client, "POST", user + "/token/rotate", 200, token: admin));

            await Send(client, "DELETE", policy, 204, token: admin);
            await Send(client, "GET", audit, 403, token: token);
            await SetAuditPolicy("sys/audit");
            await Send(client, "GET", audit, 403, token: token);
            await Send(client, "PUT", role + "/policies/review", 204, token: admin);
            await Send(client, "DELETE", role, 204, token: admin);
            await Send(client, "POST", role, 201, token: admin);
            await Send(client, "PUT", role + "/policies/review", 204, token: admin);
            await Send(client, "GET", audit, 403, token: token);
            await Send(client, "PUT", binding, 204, token: admin);
            await Send(client, "DELETE", user, 204, token: admin);
            await Send(client, "GET", user, 404, token: admin);
            await Send(client, "GET", audit, 401, token: token);
            var recreated = UserToken(await Send(client, "POST", user, 201, token: admin));
            await Send(client, "GET", audit, 403, token: recreated);
            await Send(client, "DELETE", adminPath, 409, token: admin);
            await Send(client, "PATCH", adminPath, 409, new { enabled = false }, admin);
            await Send(client, "POST", adminPath + "/token/revoke", 409, token: admin);
            var newAdmin = UserToken(await Send(client, "POST", adminPath + "/token/rotate", 200, token: admin));
            await Send(client, "GET", audit, 401, token: admin);
            var recorded = await Send(client, "GET", audit, 200, token: newAdmin);
            AssertNoSecret(newAdmin, recorded);
            AssertNoSecret(rotated, recorded);
            var events = JsonSerializer.Deserialize<GetAuditResponse>(recorded, JsonSerializerOptions.Web)!.Events;
            Assert.Contains(events, x => x.SubjectName == "manager" && x.Path == audit && x.StatusCode == 200);
            Assert.Contains(events, x => x.SubjectName == "admin" && x.Path == user && x.Method == "DELETE" && x.StatusCode == 204);

            Task<string> SetAuditPolicy(params string[] paths) => Send(client, "PUT", policy, 204, new
            {
                rules = paths.Select(path => new { path, capabilities = new[] { "read" } }).ToArray()
            }, admin);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task KvMigratesOldCiphertextAndSupportsCasAndVersionLifecycle()
    {
        var directory = Directory.CreateTempSubdirectory("vault-api-versions-");
        var connectionString = $"Data Source={Path.Combine(directory.FullName, "vault.db")};Pooling=False";
        const string path = "/v1/secrets/kv/team/record", versions = "/v1/secret-versions/kv/team/record";
        try
        {
            var options = new DbContextOptionsBuilder<VaultDbContext>().UseSqlite(connectionString).Options;
            await using var legacyDb = new VaultDbContext(options);
            await legacyDb.GetService<IMigrator>().MigrateAsync("AccessManagement");
            using var legacyBarrier = new VaultBarrier(new SqliteVaultSealStore(new TestDbFactory(options)));
            var shares = legacyBarrier.Initialize(3, 2, legacyBarrier.GetBootstrapToken()!);
            legacyBarrier.Unseal(shares[0]);
            legacyBarrier.Unseal(shares[2]);
            var ciphertext = legacyBarrier.Encrypt("{\"value\":\"legacy\"}"u8, "vault:engine:v1:kv/team/record"u8);
            await legacyDb.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO KvSecrets (Path, Ciphertext) VALUES ({"team/record"}, {ciphertext})");
            var deletedCiphertext = legacyBarrier.Encrypt("{\"value\":\"legacy-deleted\"}"u8, "vault:engine:v1:kv/team/deleted"u8);
            await legacyDb.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO KvSecrets (Path, Ciphertext, DeletedAt) VALUES ({"team/deleted"}, {deletedCiphertext}, {DateTimeOffset.UtcNow})");

            using var host = new VaultHost(connectionString);
            using var client = Start(host, out var startup);
            await Unseal(client, shares);
            var admin = UserToken(await Send(client, "POST", "/v1/sys/bootstrap-admin", 201,
                header: ("X-Vault-Admin-Bootstrap-Token", BootstrapToken(startup, "Vault admin bootstrap token"))));
            var first = JsonSerializer.Deserialize<Vault.Api.Contracts.Responses.Secrets.GetSecretResponse>(
                await Send(client, "GET", path, 200, token: admin), JsonSerializerOptions.Web)!;
            Assert.Equal(1, first.Metadata!.Version);
            Assert.Null(first.Metadata.CreatedAt);
            AssertSecretMatches("legacy", first.Data.GetProperty("value").GetString());
            await Send(client, "GET", "/v1/secrets/kv/team/deleted", 404, token: admin);
            await Send(client, "POST", "/v1/secret-versions/kv/1/team/deleted", 204, token: admin);
            AssertSecretMatches("legacy-deleted", SecretValue(await Send(client, "GET", "/v1/secrets/kv/team/deleted", 200, token: admin)));
            await Send(client, "PUT", path, 409, new { data = new { value = "stale" }, cas = 0 }, admin);
            await Send(client, "PUT", path, 204, new { data = new { value = "second" }, cas = 1 }, admin,
                expectedVersionHeader: "2");
            await Send(client, "PUT", path, 409, new { data = new { value = "stale" }, cas = 1 }, admin);
            AssertSecretMatches("second", SecretValue(await Send(client, "GET", path, 200, token: admin)));
            AssertSecretMatches("legacy", SecretValue(await Send(client, "GET", path + "?version=1", 200, token: admin)));
            await Send(client, "DELETE", path + "?version=2", 204, token: admin);
            await Send(client, "GET", path, 404, token: admin);
            AssertSecretMatches("legacy", SecretValue(await Send(client, "GET", path + "?version=1", 200, token: admin)));
            await Send(client, "POST", "/v1/secret-versions/kv/2/team/record", 204, token: admin);
            AssertSecretMatches("second", SecretValue(await Send(client, "GET", path, 200, token: admin)));

            var user = UserToken(await Send(client, "POST", "/v1/sys/users/editor", 201, token: admin));
            await Send(client, "POST", "/v1/sys/roles/editor", 201, token: admin);
            await Send(client, "PUT", "/v1/sys/policies/editor", 204, new
            {
                rules = new[] { new { path = "kv/team/record", capabilities = new[] { "read", "update", "delete" } } }
            }, admin);
            await Send(client, "PUT", "/v1/sys/roles/editor/policies/editor", 204, token: admin);
            await Send(client, "PUT", "/v1/sys/subjects/user/editor/roles/editor", 204, token: admin);
            await Send(client, "DELETE", "/v1/secret-versions/kv/2/team/record", 403, token: user);
            await Send(client, "DELETE", "/v1/secret-versions/kv/2/team/record", 204, token: admin);
            await Send(client, "POST", "/v1/secret-versions/kv/2/team/record", 409, token: user);
            await Send(client, "GET", path, 404, token: admin);
            await Send(client, "POST", path, 409, new { data = new { }, cas = 0 }, admin);
            await Send(client, "POST", path, 201, new { data = new { value = "third" }, cas = 2 }, admin,
                expectedVersionHeader: "3");
            var history = JsonSerializer.Deserialize<Vault.Api.Contracts.Responses.Secrets.GetSecretHistoryResponse>(
                await Send(client, "GET", versions, 200, token: user), JsonSerializerOptions.Web)!.Versions;
            Assert.Equal([3L, 2L, 1L], history.Select(x => x.Version));
            Assert.NotNull(history[1].DestroyedAt);

            var concurrent = await Task.WhenAll(Task.Run(() => TryUpdate("left")), Task.Run(() => TryUpdate("right")));
            Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], concurrent.Order());

            await using var db = new SqliteConnection(connectionString);
            await db.OpenAsync();
            await using var query = db.CreateCommand();
            query.CommandText = "SELECT Ciphertext FROM KvSecretVersions WHERE Path = 'team/record' AND Version = 2";
            Assert.Equal(DBNull.Value, await query.ExecuteScalarAsync());

            async Task<HttpStatusCode> TryUpdate(string value)
            {
                using var request = new HttpRequestMessage(HttpMethod.Put, path)
                    { Content = JsonContent.Create(new { data = new { value }, cas = 3 }) };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admin);
                using var response = await client.SendAsync(request);
                return response.StatusCode;
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task SealRequiresAdminAndSeparateQuorumRecoveryRotatesRoot()
    {
        var directory = Directory.CreateTempSubdirectory("vault-api-operators-");
        var connectionString = $"Data Source={Path.Combine(directory.FullName, "vault.db")};Pooling=False";
        const string seal = "/v1/sys/seal", recover = "/v1/sys/generate-root", audit = "/v1/sys/audit";
        try
        {
            using var host = new VaultHost(connectionString);
            using var client = Start(host, out var startup);
            var initialized = await Send(client, "POST", "/v1/sys/init", 200, new { shares = 3, threshold = 2 },
                header: ("X-Vault-Bootstrap-Token", BootstrapToken(startup, "Vault bootstrap token")));
            var shares = JsonSerializer.Deserialize<PostInitResponse>(initialized, JsonSerializerOptions.Web)!.UnsealShares;
            await Send(client, "POST", recover, 503, new { shares = new[] { shares[0], shares[1] } });
            await Unseal(client, shares);
            var admin = UserToken(await Send(client, "POST", "/v1/sys/bootstrap-admin", 201,
                header: ("X-Vault-Admin-Bootstrap-Token", BootstrapToken(startup, "Vault admin bootstrap token"))));
            var user = UserToken(await Send(client, "POST", "/v1/sys/users/alice", 201, token: admin));
            await Send(client, "POST", seal, 401);
            await Send(client, "POST", seal, 403, token: user);
            await Send(client, "POST", seal, 204, token: admin);
            await Send(client, "GET", audit, 503, token: admin);
            await Send(client, "POST", recover, 503, new { shares = new[] { shares[1], shares[2] } });
            await Unseal(client, shares);
            await Send(client, "POST", recover, 400, new { shares = new[] { shares[1] } });
            await Send(client, "POST", recover, 400, new { shares = new[] { shares[1], shares[1] } });
            var modifiedShare = Convert.FromBase64String(shares[2]);
            modifiedShare[^1] ^= 1;
            await Send(client, "POST", recover, 400, new { shares = new[] { shares[1], Convert.ToBase64String(modifiedShare) } });
            await Send(client, "GET", audit, 200, token: admin);
            var recovered = UserToken(await Send(client, "POST", recover, 200, new { shares = new[] { shares[1], shares[2] } }));
            await Send(client, "GET", audit, 401, token: admin);
            var events = await Send(client, "GET", audit, 200, token: recovered);
            AssertNoSecret(admin, events);
            AssertNoSecret(recovered, events);
            Assert.All(shares, share => AssertNoSecret(share, events));
            var entries = JsonSerializer.Deserialize<GetAuditResponse>(events, JsonSerializerOptions.Web)!.Events;
            Assert.Contains(entries, entry => entry.Path == seal && entry.SubjectName == "admin" && entry.StatusCode == 204);
            Assert.Contains(entries, entry => entry.Path == recover && entry.StatusCode == 200);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task ExistingSealCanBootstrapAdminWithoutReinitialization()
    {
        var directory = Directory.CreateTempSubdirectory("vault-api-upgrade-");
        var connectionString = $"Data Source={Path.Combine(directory.FullName, "vault.db")};Pooling=False";
        try
        {
            var options = new DbContextOptionsBuilder<VaultDbContext>().UseSqlite(connectionString).Options;
            await using var legacyDb = new VaultDbContext(options);
            await legacyDb.GetService<IMigrator>().MigrateAsync("InitialVaultSeal");
            using var barrier = new VaultBarrier(new SqliteVaultSealStore(new TestDbFactory(options)));
            var shares = barrier.Initialize(3, 2, barrier.GetBootstrapToken()!);

            using var host = new VaultHost(connectionString);
            using var client = Start(host, out var startup);
            AssertNoSecret("Vault bootstrap token", startup);
            var setup = BootstrapToken(startup, "Vault admin bootstrap token");
            await Unseal(client, shares);
            await Send(client, "POST", "/v1/sys/bootstrap-admin", 201, header: ("X-Vault-Admin-Bootstrap-Token", setup));
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class TestDbFactory(DbContextOptions<VaultDbContext> options) : IDbContextFactory<VaultDbContext>
    {
        public VaultDbContext CreateDbContext() => new(options);
    }

    private static Task<string> SetPolicy(HttpClient client, string admin, params string[] capabilities) =>
        Send(client, "PUT", "/v1/sys/policies/team", 204, new { rules = new[] { new { path = "kv/team/*", capabilities } } }, admin);

    private static async Task Unseal(HttpClient client, IReadOnlyList<string> shares)
    {
        await Send(client, "POST", "/v1/sys/unseal", 200, new { share = shares[0] });
        var response = await Send(client, "POST", "/v1/sys/unseal", 200, new { share = shares[2] });
        Assert.False(JsonSerializer.Deserialize<PostUnsealResponse>(response, JsonSerializerOptions.Web)!.Sealed);
    }

    private static string UserToken(string json) => JsonSerializer.Deserialize<PostUserResponse>(json, JsonSerializerOptions.Web)!.Token;

    private static async Task<string> Send(HttpClient client, string method, string path, int status, object? data = null,
        string? token = null, (string Name, string Value)? header = null, string? expectedVersionHeader = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (data is not null) request.Content = JsonContent.Create(data);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (header is { } pair) request.Headers.Add(pair.Name, pair.Value);
        using var response = await client.SendAsync(request);
        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        if (expectedVersionHeader is not null)
            Assert.Equal(expectedVersionHeader, Assert.Single(response.Headers.GetValues("X-Vault-Secret-Version")));
        return await response.Content.ReadAsStringAsync();
    }

    private static HttpClient Start(VaultHost host, out string startup)
    {
        var client = host.CreateClient();
        startup = "";
        if (!File.Exists(host.BootstrapFile)) return client;
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(host.BootstrapFile));
        startup = File.ReadAllText(host.BootstrapFile);
        File.Delete(host.BootstrapFile);
        return client;
    }

    private static string BootstrapToken(string startup, string name) => startup.Split('\n')
        .Single(line => line.StartsWith(name + " (", StringComparison.Ordinal)).Trim().Split(' ')[^1];

    private sealed class VaultHost(string connectionString, TimeProvider? clock = null,
        Action<IServiceCollection>? configure = null) : WebApplicationFactory<Program>
    {
        public string BootstrapFile { get; } = new SqliteConnectionStringBuilder(connectionString).DataSource + "." +
            Guid.NewGuid().ToString("N") + ".bootstrap";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development").UseSetting("ConnectionStrings:Vault", connectionString)
                .UseSetting("Vault:BootstrapFile", BootstrapFile);
            if (configure is not null) builder.ConfigureServices(configure);
            if (clock is not null) builder.ConfigureServices(services => services.AddSingleton(clock));
        }
    }

    private static void AssertNoSecret(string value, string text) =>
        Assert.False(text.Contains(value, StringComparison.Ordinal), "Sensitive material appeared in the response.");

    private static string? SecretValue(string response, string property = "value")
    {
        using var json = JsonDocument.Parse(response);
        return json.RootElement.GetProperty("data").GetProperty(property).GetString();
    }

    private static void AssertSecretMatches(string expected, string? value) =>
        Assert.True(string.Equals(expected, value, StringComparison.Ordinal), "Unexpected secret contents.");
}
