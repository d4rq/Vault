using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Vault.Api.Contracts.Responses.Access;
using Vault.Api.Contracts.Responses.Secrets;
using Vault.Api.Contracts.Responses.System;
using Vault.Api.Data.Sqlite;
using Xunit;

namespace Vault.Api.Tests;

public sealed partial class AccessApiTests
{
    [Fact]
    public async Task BrowseShowsOnlyDiscoverablePathsWithoutChangingListOrReadPermissions()
    {
        var directory = Directory.CreateTempSubdirectory("vault-browse-");
        const string root = "/v1/secrets/kv";
        try
        {
            using var host = new VaultHost($"Data Source={Path.Combine(directory.FullName, "vault.db")};Pooling=False");
            using var client = Start(host, out var startup);
            var initialized = await Send(client, "POST", "/v1/sys/init", 200, new { shares = 3, threshold = 2 },
                header: ("X-Vault-Bootstrap-Token", BootstrapToken(startup, "Vault bootstrap token")));
            await Send(client, "GET", $"{root}?browse=true", 503);
            await Unseal(client, JsonSerializer.Deserialize<PostInitResponse>(initialized, JsonSerializerOptions.Web)!.UnsealShares);
            var admin = UserToken(await Send(client, "POST", "/v1/sys/bootstrap-admin", 201,
                header: ("X-Vault-Admin-Bootstrap-Token", BootstrapToken(startup, "Vault admin bootstrap token"))));
            var reader = UserToken(await Send(client, "POST", "/v1/sys/users/reader", 201, token: admin));
            foreach (var key in new[] { "test/direct", "test/deep/item", "testing/not-a-match", "another/readable", "another/private", "archive/version", "test/hidden" })
                await Send(client, "POST", $"{root}/{key}", 201, new { data = new { key } }, admin);
            await Send(client, "PUT", $"{root}/archive/version", 204, new { data = new { key = "second-version" }, cas = 1 }, admin);
            await Send(client, "DELETE", $"{root}/archive/version?version=2", 204, token: admin);
            await Send(client, "DELETE", $"{root}/test/hidden", 204, token: admin);

            async Task<string[]> Browse(string suffix, string token) => JsonSerializer.Deserialize<ListSecretsResponse>(
                await Send(client, "GET", $"{root}{suffix}?browse=true", 200, token: token), JsonSerializerOptions.Web)!.Keys.ToArray();

            await Send(client, "GET", $"{root}?browse=true", 401);
            Assert.Empty(await Browse("", reader));
            await Send(client, "POST", "/v1/sys/roles/browser", 201, token: admin);
            await Send(client, "PUT", "/v1/sys/policies/browse-scoped", 204, new
            {
                rules = new[]
                {
                    new { path = "kv/test", capabilities = new[] { "list" } },
                    new { path = "kv/another/readable", capabilities = new[] { "read" } },
                    new { path = "kv/archive/*", capabilities = new[] { "read", "list" } },
                    new { path = "kv/testing/*", capabilities = new[] { "update" } }
                }
            }, admin);
            await Send(client, "PUT", "/v1/sys/roles/browser/policies/browse-scoped", 204, token: admin);
            await Send(client, "PUT", "/v1/sys/subjects/user/reader/roles/browser", 204, token: admin);

            var permissions = await Send(client, "GET", "/v1/sys/capabilities?path=kv%2Ftest&directory=true", 200, token: reader);
            Assert.DoesNotContain("browse-scoped", permissions);
            Assert.DoesNotContain("browser", permissions);
            var rights = JsonSerializer.Deserialize<GetCapabilitiesResponse>(permissions, JsonSerializerOptions.Web)!;
            Assert.False(rights.Administrator);
            Assert.False(rights.AuditRead);
            Assert.False(rights.CreateBelow);
            Assert.Equal(new[] { "list" }, rights.Capabilities);
            await Send(client, "GET", "/v1/sys/capabilities?path=kv%2Ftest", 401);
            await Send(client, "GET", "/v1/sys/users/reader", 403, token: reader);
            var user = JsonSerializer.Deserialize<GetUserResponse>(await Send(client, "GET", "/v1/sys/users/reader", 200, token: admin), JsonSerializerOptions.Web)!;
            Assert.Contains(user.Grants, grant => grant is { Role: "browser", Policy: "browse-scoped", Path: "kv/another/readable" } && grant.Capabilities.SequenceEqual(["read"]));

            Assert.Equal(new[] { "another/", "archive/", "test/" }, await Browse("", reader));
            Assert.Equal(new[] { "version" }, await Browse("/archive", reader));
            Assert.DoesNotContain("archive/", await Send(client, "LIST", root, 200, token: admin));
            await Send(client, "GET", $"{root}/archive/version", 404, token: reader);
            Assert.Contains("archive/version", await Send(client, "GET", $"{root}/archive/version?version=1", 200, token: reader));
            var history = JsonSerializer.Deserialize<GetSecretHistoryResponse>(await Send(client, "GET",
                "/v1/secret-versions/kv/archive/version", 200, token: reader), JsonSerializerOptions.Web)!;
            Assert.NotNull(Assert.Single(history.Versions, version => version.Version == 2).DeletedAt);
            await Send(client, "POST", "/v1/secret-versions/kv/2/archive/version", 204, token: admin);
            Assert.Contains("second-version", await Send(client, "GET", $"{root}/archive/version", 200, token: reader));
            await Send(client, "DELETE", "/v1/secret-versions/kv/2/archive/version", 204, token: admin);
            Assert.Equal(new[] { "version" }, await Browse("/archive", reader));
            Assert.Equal(new[] { "deep/", "direct" }, await Browse("/test", reader));
            Assert.Equal(new[] { "readable" }, await Browse("/another", reader));
            Assert.Empty(await Browse("/test/deep", reader));
            Assert.Empty(await Browse("/testing", reader));
            Assert.Equal(new[] { "another/", "archive/", "test/", "testing/" }, await Browse("", admin));
            await Send(client, "LIST", root, 403, token: reader);
            await Send(client, "GET", $"{root}?list=true", 403, token: reader);
            await Send(client, "GET", $"{root}/test/direct", 403, token: reader);
            await Send(client, "GET", $"{root}/another/readable", 200, token: reader);
            await Send(client, "DELETE", "/v1/sys/subjects/user/reader/roles/browser", 204, token: admin);
            Assert.Empty(await Browse("", reader));

            await Send(client, "PUT", "/v1/sys/policies/browse-scoped", 204, new
            {
                rules = new[]
                {
                    new { path = "kv/test/nested/*", capabilities = new[] { "create" } },
                    new { path = "sys/audit", capabilities = new[] { "read" } }
                }
            }, admin);
            await Send(client, "PUT", "/v1/sys/subjects/user/reader/roles/browser", 204, token: admin);
            async Task<GetCapabilitiesResponse> RightsOf(string path, bool directory) => JsonSerializer.Deserialize<GetCapabilitiesResponse>(
                await Send(client, "GET", $"/v1/sys/capabilities?path={Uri.EscapeDataString(path)}&directory={directory}", 200, token: reader),
                JsonSerializerOptions.Web)!;
            var rootRights = await RightsOf("kv", true);
            Assert.True(rootRights.AuditRead);
            Assert.True(rootRights.CreateBelow);
            Assert.False((await RightsOf("kv/testing", true)).CreateBelow);
            Assert.True((await RightsOf("kv/test/nested/deep", true)).CreateBelow);
            Assert.Equal(new[] { "create" }, (await RightsOf("kv/test/nested/item", false)).Capabilities);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task CurrentVersionsMigrationBackfillsUnavailableLatestVersions()
    {
        using var directory = new TestDirectory();
        var connection = directory.Connection("kv-migration");
        var options = new DbContextOptionsBuilder<VaultDbContext>().UseSqlite(connection).Options;
        await using var db = new VaultDbContext(options);
        await db.GetService<IMigrator>().MigrateAsync("20261212112913_CredentialCleanupIndexes");
        await Execute(connection, """
            INSERT INTO KvSecretVersions (Path, Version, Ciphertext, DeletedAt, DestroyedAt) VALUES
              ('team/active', 1, X'01', NULL, NULL),
              ('team/deleted', 1, X'02', NULL, NULL),
              ('team/deleted', 2, X'03', '2026-01-01 00:00:00+00:00', NULL),
              ('team/destroyed', 1, X'04', NULL, NULL),
              ('team/destroyed', 2, NULL, NULL, '2026-01-01 00:00:00+00:00');
            """);
        await db.Database.MigrateAsync();
        var store = new SqliteKvStore(db);
        Assert.Equal(new[] { ("team/active", true), ("team/deleted", false), ("team/destroyed", false) },
            store.ListLatestPaths("team/", includeUnavailable: true).OrderBy(entry => entry.Path));
        Assert.Equal(("team/active", true), Assert.Single(store.ListLatestPaths("team/", includeUnavailable: false)));
        Assert.Equal(2, store.Latest("team/deleted")?.Version);
        Assert.Equal(1, store.Read("team/destroyed", 1)?.Metadata.Version);
    }

    [Fact]
    public Task HistoryCanPageWhileNewVersionsAreWritten() => WithInitializedVault(async (client, admin, _, _) =>
    {
        const string key = "/v1/secrets/kv/paged";
        const string history = "/v1/secret-versions/kv/paged";
        await Send(client, "POST", key, 201, new { data = new { } }, admin);
        for (var current = 1; current <= 2; current++)
            await Send(client, "PUT", key, 204, new { data = new { }, cas = current }, admin);
        var first = Deserialize<GetSecretHistoryResponse>(await Send(client, "GET", history + "?limit=2", 200, token: admin));
        Assert.Equal(new long[] { 3, 2 }, first.Versions.Select(version => version.Version));
        Assert.Equal("2", first.NextBefore);
        await Send(client, "PUT", key, 204, new { data = new { }, cas = 3 }, admin);
        var second = Deserialize<GetSecretHistoryResponse>(await Send(client, "GET", history + "?limit=2&before=2", 200, token: admin));
        Assert.Equal(1, Assert.Single(second.Versions).Version);
        Assert.Null(second.NextBefore);
        using var legacy = JsonDocument.Parse(await Send(client, "GET", history, 200, token: admin));
        Assert.Equal(4, legacy.RootElement.GetProperty("versions").GetArrayLength());
        Assert.False(legacy.RootElement.TryGetProperty("nextBefore", out _));
        await Send(client, "GET", history + "?limit=501", 400, token: admin);
        await Send(client, "GET", history + "?before=0", 400, token: admin);
        await Send(client, "GET", history + "?limit=2", 401);
    });
}
