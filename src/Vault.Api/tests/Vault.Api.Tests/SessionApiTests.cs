using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net.Http.Json;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Vault.Api.Contracts.Responses.Auth;
using Vault.Api.Contracts.Responses.System;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;
using Vault.Api.Data.Sqlite;
using Vault.Api.Infrastructure.Services.Application;
using Vault.Api.Infrastructure.Services.Cryptography;
using Xunit;

namespace Vault.Api.Tests;

public sealed partial class AccessApiTests
{
    [Fact]
    public async Task LegacySessionsKeepAclAndAdminCanRecoverThroughHttp()
    {
        using var directory = new TestDirectory();
        var connection = directory.Connection("legacy");
        var user = LegacyCredential();
        var admin = LegacyCredential();
        var options = new DbContextOptionsBuilder<VaultDbContext>().UseSqlite(connection).Options;
        await using var oldDb = new VaultDbContext(options);
        await oldDb.GetService<IMigrator>().MigrateAsync("KvVersions");
        using var oldBarrier = new VaultBarrier(new SqliteVaultSealStore(new TestDbFactory(options)));
        var shares = oldBarrier.Initialize(3, 2, oldBarrier.GetBootstrapToken()!);
        const string rules = """[{"Path":"kv/team/*","Capabilities":4}]""";
        await oldDb.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO Subjects (Type, Name, TokenHash, Administrator) VALUES
                ('user','admin',{admin.Hash},1), ('user','reader',{user.Hash},0);
            INSERT INTO Roles (Name) VALUES ('reader');
            INSERT INTO Policies (Name, RulesJson) VALUES ('reader', {rules});
            INSERT INTO RolePolicies (Role, Policy) VALUES ('reader','reader');
            INSERT INTO SubjectRoles (Type, Name, Role) VALUES ('user','reader','reader');
            """);

        using var host = new VaultHost(connection);
        using var client = Start(host, out var startup);
        Assert.True(startup.Length == 0, "An already bootstrapped database generated bootstrap credentials.");
        await Unseal(client, shares);

        const string key = "/v1/secrets/kv/team/item";
        const string userPath = "/v1/sys/users/reader";
        await Send(client, "POST", key, 201, new { data = new { value = "migrated-acl" } }, admin.Token);
        await Send(client, "GET", key, 200, token: user.Token);
        await Send(client, "GET", "/v1/sys/users", 403, token: user.Token);
        await Send(client, "PATCH", userPath, 204, new { enabled = false }, admin.Token);
        await Send(client, "GET", key, 401, token: user.Token);
        await Send(client, "PATCH", userPath, 204, new { enabled = true }, admin.Token);
        await Send(client, "GET", key, 200, token: user.Token);
        var rotated = UserToken(await Send(client, "POST", userPath + "/token/rotate", 200, token: admin.Token));
        await Send(client, "GET", key, 401, token: user.Token);
        await Send(client, "GET", key, 200, token: rotated);
        await Send(client, "POST", userPath + "/token/revoke", 204, token: admin.Token);
        await Send(client, "GET", key, 401, token: rotated);
        var recovered = UserToken(await Send(client, "POST", "/v1/sys/generate-root", 200, new { shares = shares.Take(2) }));
        await Send(client, "GET", "/v1/sys/users", 401, token: admin.Token);
        await Send(client, "GET", "/v1/sys/users", 200, token: recovered);
    }

    private static (string Token, string Hash) LegacyCredential()
    {
        var value = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        return ("user." + value, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))));
    }

    [Fact]
    public Task CredentialCleanupBoundsEachPassAndPreservesLiveCredentialsAndAudit()
    {
        var clock = new TestClock();
        return WithInitializedVault(async (client, admin, _, connection) =>
        {
            const string rolePath = "/v1/auth/approle/roles/agent";
            const string ids = rolePath + "/secret-ids";
            var role = Deserialize<AppRoleResponse>(await Send(client, "POST", rolePath, 201,
                new { tokenTtlSeconds = 3600 }, admin));
            await Send(client, "POST", "/v1/sys/users/legacy-reader", 201, token: admin);
            var legacy = LegacyCredential();
            var exhausted = await Issue(1);
            var expiredSession = await Login(exhausted);
            var revoked = await Issue(2);
            await Send(client, "DELETE", ids + "/" + revoked.Accessor, 204, token: admin);
            clock.Advance(8 * 86400);
            var live = await Issue(2);
            var activeSession = await Login(live);
            var recentlyExhausted = await Issue(1);
            await Login(recentlyExhausted);

            var options = new DbContextOptionsBuilder<VaultDbContext>().UseSqlite(connection).Options;
            await using var db = new VaultDbContext(options);
            var cutoff = clock.GetUtcNow().AddDays(-7).UtcTicks;
            var future = clock.GetUtcNow().AddDays(1).UtcTicks;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO Sessions (TokenHash, SubjectType, SubjectName, Method)
                VALUES ({legacy.Hash}, 'user', 'legacy-reader', 0);
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i < 129)
                INSERT INTO Sessions (TokenHash, SubjectType, SubjectName, Method, ExpiresAtTicks, RevokedAtTicks)
                SELECT 'expired-' || i, 'user', 'legacy-reader', 1, {cutoff}, NULL FROM n
                UNION ALL SELECT 'revoked-' || i, 'user', 'legacy-reader', 0, NULL, {cutoff} FROM n;
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i < 129)
                INSERT INTO AppRoleSecretIds (Accessor, RoleName, Hash, ExpiresAtTicks, RemainingUses, RevokedAtTicks)
                SELECT 'expired-' || i, 'agent', 'expired-' || i, {cutoff}, 2, NULL FROM n
                UNION ALL SELECT 'revoked-' || i, 'agent', 'revoked-' || i, {future}, 2, {cutoff} FROM n;
                """);

            var cleanup = new SqliteCredentialCleanup(new TestDbFactory(options), clock);
            var before = await Counts();
            await cleanup.RunBatchAsync();
            var first = await Counts();
            Assert.Equal((before.Sessions - 256, before.SecretIds - 256, before.Audit), first);
            await cleanup.RunBatchAsync();
            var drained = await Counts();
            Assert.Equal((5L, 2L, before.Audit), drained);
            await cleanup.RunBatchAsync();
            Assert.Equal(drained, await Counts());

            await Send(client, "GET", "/v1/sys/users", 200, token: admin);
            await Send(client, "GET", "/v1/sys/capabilities", 200, token: legacy.Token);
            await Send(client, "GET", "/v1/sys/capabilities", 200, token: activeSession);
            await Send(client, "GET", "/v1/sys/capabilities", 401, token: expiredSession);
            await Send(client, "DELETE", ids + "/" + exhausted.Accessor, 404, token: admin);
            await Send(client, "DELETE", ids + "/" + revoked.Accessor, 404, token: admin);
            await Send(client, "DELETE", ids + "/" + recentlyExhausted.Accessor, 204, token: admin);
            await Login(live);
            await Send(client, "POST", "/v1/auth/approle/login", 401, new { role.RoleId, live.SecretId });

            async Task<(long Sessions, long SecretIds, long Audit)> Counts() =>
                (await db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM Sessions").SingleAsync(),
                 await db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM AppRoleSecretIds").SingleAsync(),
                 await db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM AuditEvents").SingleAsync());

            async Task<PostSecretIdResponse> Issue(int maxUses) => Deserialize<PostSecretIdResponse>(
                await Send(client, "POST", ids, 201, new { ttlSeconds = 86400, maxUses }, admin));

            async Task<string> Login(PostSecretIdResponse secret) => Deserialize<PostAppRoleLoginResponse>(
                await Send(client, "POST", "/v1/auth/approle/login", 200, new { role.RoleId, secret.SecretId })).Token;
        }, clock);
    }

    [Fact]
    public Task AppRoleManagementListsOnlyUsableCredentialsAndOwnBindings() =>
        WithInitializedVault(async (client, admin, _, _) =>
        {
            const string roles = "/v1/auth/approle/roles";
            const string role = roles + "/agent";
            var user = UserToken(await Send(client, "POST", "/v1/sys/users/agent", 201, token: admin));
            await Send(client, "POST", role, 201, new { }, admin);
            await Send(client, "GET", roles, 403, token: user);
            await Send(client, "GET", role, 403, token: user);
            await Send(client, "GET", roles, 401);
            Assert.Equal(["agent"], Deserialize<Vault.Api.Contracts.Responses.Access.GetAccessListResponse>(
                await Send(client, "GET", roles, 200, token: admin)).Names);
            await Send(client, "POST", "/v1/sys/roles/team", 201, token: admin);
            await Send(client, "PUT", "/v1/sys/subjects/user/agent/roles/team", 204, token: admin);
            var secret = Deserialize<PostSecretIdResponse>(await Send(client, "POST", role + "/secret-ids", 201,
                new { maxUses = 2 }, admin));
            var json = await Send(client, "GET", role, 200, token: admin);
            AssertNoSecret(secret.SecretId, json);
            Assert.DoesNotContain("hash", json, StringComparison.OrdinalIgnoreCase);
            var card = Deserialize<GetAppRoleResponse>(json);
            Assert.Empty(card.Roles);
            Assert.Equal(secret.Accessor, Assert.Single(card.SecretIds).Accessor);
            await Send(client, "PUT", "/v1/sys/subjects/approle/agent/roles/team", 204, token: admin);
            await Send(client, "POST", "/v1/auth/approle/login", 200, new { card.RoleId, secret.SecretId });
            var updated = Deserialize<GetAppRoleResponse>(await Send(client, "GET", role, 200, token: admin));
            Assert.Equal(["team"], updated.Roles);
            Assert.Equal(1, Assert.Single(updated.SecretIds).RemainingUses);
            await Send(client, "DELETE", role + "/secret-ids/" + secret.Accessor, 204, token: admin);
            Assert.Empty(Deserialize<GetAppRoleResponse>(await Send(client, "GET", role, 200, token: admin)).SecretIds);
        });

    [Fact]
    public Task AppRoleSessionsUseCurrentAclAndExpireOrRevoke()
    {
        var clock = new TestClock();
        return WithInitializedVault(async (client, admin, _, _) =>
        {
            const string rolePath = "/v1/auth/approle/roles/agent";
            const string loginPath = "/v1/auth/approle/login";
            const string key = "/v1/secrets/kv/team/item";
            var role = Deserialize<AppRoleResponse>(await Send(client, "POST", rolePath, 201,
                new { tokenTtlSeconds = 10 }, admin));
            await Send(client, "POST", key, 201, new { data = new { value = "fixture" } }, admin);
            var usable = await Issue();
            var issued = Deserialize<PostAppRoleLoginResponse>(
                await Send(client, "POST", loginPath, 200, new { role.RoleId, usable.SecretId }));
            Assert.Equal(clock.GetUtcNow().AddSeconds(10), issued.ExpiresAt);
            await Send(client, "GET", key, 403, token: issued.Token);
            await Send(client, "GET", "/v1/sys/users", 403, token: issued.Token);
            await Send(client, "POST", rolePath + "/secret-ids", 403, new { }, issued.Token);

            await Send(client, "POST", "/v1/sys/roles/team", 201, token: admin);
            await SetPolicy(client, admin, "read");
            await Send(client, "PUT", "/v1/sys/roles/team/policies/team", 204, token: admin);
            await Send(client, "PUT", "/v1/sys/subjects/approle/agent/roles/team", 204, token: admin);
            await Send(client, "GET", key, 200, token: issued.Token);
            await Send(client, "PUT", key, 403, new { data = new { } }, issued.Token);
            await Send(client, "DELETE", rolePath + "/secret-ids/" + usable.Accessor, 204, token: admin);
            await Send(client, "POST", loginPath, 401, new { role.RoleId, usable.SecretId });
            await Send(client, "GET", key, 200, token: issued.Token);
            await Send(client, "DELETE", "/v1/sys/subjects/approle/agent/roles/team", 204, token: admin);
            await Send(client, "GET", key, 403, token: issued.Token);
            clock.Advance(10);
            await Send(client, "GET", key, 401, token: issued.Token);

            var shortLived = await Issue(ttlSeconds: 1);
            clock.Advance(1);
            await Send(client, "POST", loginPath, 401, new { role.RoleId, shortLived.SecretId });
            var reusable = await Issue();
            var beforeDisable = Deserialize<PostAppRoleLoginResponse>(
                await Send(client, "POST", loginPath, 200, new { role.RoleId, reusable.SecretId }));
            await Send(client, "PATCH", rolePath, 204, new { enabled = false }, admin);
            await Send(client, "GET", "/v1/sys/capabilities", 401, token: beforeDisable.Token);
            await Send(client, "POST", loginPath, 401, new { role.RoleId, reusable.SecretId });
            await Send(client, "PATCH", rolePath, 204, new { enabled = true }, admin);
            await Send(client, "GET", "/v1/sys/capabilities", 401, token: beforeDisable.Token);
            await Send(client, "POST", loginPath, 200, new { role.RoleId, reusable.SecretId });
            await Send(client, "POST", loginPath, 401, new { role.RoleId, reusable.SecretId });

            async Task<PostSecretIdResponse> Issue(int ttlSeconds = 100) => Deserialize<PostSecretIdResponse>(
                await Send(client, "POST", rolePath + "/secret-ids", 201, new { ttlSeconds, maxUses = 2 }, admin));
        }, clock);
    }

    [Fact]
    public Task SingleUseAppRoleLoginIsAtomicWithAudit() => WithInitializedVault(async (client, admin, _, connection) =>
    {
        const string rolePath = "/v1/auth/approle/roles/parallel";
        const string loginPath = "/v1/auth/approle/login";
        var role = Deserialize<AppRoleResponse>(await Send(client, "POST", rolePath, 201, new { }, admin));
        var secret = Deserialize<PostSecretIdResponse>(await Send(client, "POST", rolePath + "/secret-ids", 201, new { }, admin));
        var login = new { role.RoleId, secret.SecretId };
        await Execute(connection, """
            CREATE TRIGGER RejectLoginAudit BEFORE INSERT ON AuditEvents
            WHEN NEW.Path = '/v1/auth/approle/login'
            BEGIN SELECT RAISE(ABORT, 'forced audit failure'); END;
            """);
        var failed = await Send(client, "POST", loginPath, 500, login);
        AssertNoSecret(secret.SecretId, failed);
        AssertNoSecret("\"token\"", failed);
        await Execute(connection, "DROP TRIGGER RejectLoginAudit;");

        // TestServer can complete synchronous controller work inline. Start both requests on separate tasks.
        using var ready = new Barrier(2);
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            ready.SignalAndWait(TimeSpan.FromSeconds(10));
            return await client.PostAsJsonAsync(loginPath, login);
        })));
        try
        {
            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Unauthorized], concurrent.Select(x => x.StatusCode).Order());
            var issued = Deserialize<PostAppRoleLoginResponse>(await concurrent.Single(x => x.IsSuccessStatusCode).Content.ReadAsStringAsync());
            await Send(client, "GET", "/v1/sys/capabilities", 200, token: issued.Token);
            await Send(client, "POST", loginPath, 401, login);
        }
        finally
        {
            foreach (var response in concurrent) response.Dispose();
        }
    });

    [Fact]
    public async Task AppRoleLoginIsAtomicThroughApplicationInterface()
    {
        using var directory = new TestDirectory();
        var connection = directory.Connection("app-login");
        using var host = new VaultHost(connection);
        using var client = Start(host, out var startup);
        var result = Deserialize<PostInitResponse>(await Send(client, "POST", "/v1/sys/init", 200,
            new { shares = 1, threshold = 1 },
            header: ("X-Vault-Bootstrap-Token", BootstrapToken(startup, "Vault bootstrap token"))));
        await Send(client, "POST", "/v1/sys/unseal", 200, new { share = result.UnsealShares[0] });
        var admin = UserToken(await Send(client, "POST", "/v1/sys/bootstrap-admin", 201,
            header: ("X-Vault-Admin-Bootstrap-Token", BootstrapToken(startup, "Vault admin bootstrap token"))));

        using var scope = host.Services.CreateScope();
        var app = scope.ServiceProvider.GetRequiredService<VaultMutations>();
        var operation = new VaultOperation(VaultAccessMode.Administrator, admin, "POST", "/application/role", "fixture");
        var role = app.CreateAppRole(operation, "atomic", 60);
        var secret = app.IssueSecretId(operation, "atomic", 60, 1);
        var login = operation with { Bearer = null, Path = "/application/login" };
        await Execute(connection, """
            CREATE TRIGGER RejectLoginAudit BEFORE INSERT ON AuditEvents
            WHEN NEW.Path = '/application/login'
            BEGIN SELECT RAISE(ABORT, 'forced audit failure'); END;
            """);

        Assert.Throws<AuditCommitException>(() => app.Login(login, role.RoleId, secret.SecretId));
        await using var verify = new SqliteConnection(connection);
        await verify.OpenAsync();
        await using var sessions = verify.CreateCommand();
        sessions.CommandText = "SELECT COUNT(*) FROM Sessions WHERE SubjectType = 'approle'";
        Assert.Equal(0L, await sessions.ExecuteScalarAsync());

        await Execute(connection, "DROP TRIGGER RejectLoginAudit;");
        var issued = app.Login(login, role.RoleId, secret.SecretId);
        Assert.Equal(new Subject("approle", "atomic"), scope.ServiceProvider.GetRequiredService<SessionService>().Authenticate(issued.Token));
        Assert.Throws<AccessException>(() => app.Login(login, role.RoleId, secret.SecretId));
        Assert.Equal(1L, await sessions.ExecuteScalarAsync());
        var journal = scope.ServiceProvider.GetRequiredService<IRequestJournal>();
        Assert.Equal("atomic", Assert.Single(journal.Search(new(10, null, null, null, null, null,
            "/application/login", 200, null, null)).Events).SubjectName);
    }

    private static T Deserialize<T>(string response) => JsonSerializer.Deserialize<T>(response, JsonSerializerOptions.Web)!;

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _time = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _time;
        public void Advance(int seconds) => _time = _time.AddSeconds(seconds);
    }

    private sealed class TestDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("vault-api-test-");
        public string Connection(string name) =>
            new SqliteConnectionStringBuilder { DataSource = Path.Combine(_directory.FullName, name + ".db"), Pooling = false }.ToString();
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
