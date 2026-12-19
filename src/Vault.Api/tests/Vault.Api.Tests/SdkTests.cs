using System.Net;
using Vault.Sdk;
using Xunit;

namespace Vault.Api.Tests;

public sealed partial class AccessApiTests
{
    private sealed record DatabaseConfig(string Host, long Counter);

    [Fact]
    public async Task SdkBootstrapsAndSealsAnIsolatedVault()
    {
        using var directory = new TestDirectory();
        using var host = new VaultHost(directory.Connection("sdk"));
        using var http = Start(host, out var startup);
        using var vault = new VaultClient(http);
        Assert.True((await vault.System.GetLivenessAsync()).Live);
        Assert.False((await vault.System.GetReadinessAsync()).Ready);
        var init = await vault.System.InitializeAsync(BootstrapToken(startup, "Vault bootstrap token"), 3, 2);
        Assert.True((await vault.System.UnsealAsync(init.UnsealShares[0])).Sealed);
        Assert.False((await vault.System.UnsealAsync(init.UnsealShares[1])).Sealed);
        var admin = await vault.System.BootstrapAdministratorAsync(BootstrapToken(startup, "Vault admin bootstrap token"));
        vault.SetToken(admin.Token);
        Assert.True((await vault.System.GetCapabilitiesAsync()).Administrator);
        Assert.True((await vault.System.GetReadinessAsync()).Ready);
        await vault.System.SealAsync();
        Assert.True((await vault.System.GetSealStatusAsync()).Sealed);
        var error = await Assert.ThrowsAsync<VaultException>(() => vault.Kv.ReadAsync("test"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        Assert.Equal("urn:vault-api:problem:sealed", error.ProblemType);
    }

    [Fact]
    public Task SdkPreservesNestedPathsNumbersVersionsAndCas() => WithInitializedVault(async (http, admin, _, _) =>
    {
        using var vault = new VaultClient(http, admin);
        const string key = "team/nested/db";
        var config = new DatabaseConfig("fixture", 9007199254740993);
        Assert.Equal(1L, await vault.Kv.CreateAsync(key, config, cas: 0));
        Assert.Equal(["team/"], await vault.Kv.ListAsync());
        Assert.Equal(["db"], await vault.Kv.BrowseAsync("team/nested"));
        var first = await vault.Kv.ReadAsync<DatabaseConfig>(key);
        Assert.True(first.Data == config);
        AssertNoSecret(config.Host, first.ToString());
        var raw = await vault.Kv.ReadAsync(key);
        Assert.Equal(config.Counter, raw.Data.GetProperty("counter").GetInt64());
        Assert.Equal(2L, await vault.Kv.UpdateAsync(key, raw.Data, first.Metadata!.Version));
        var error = await Assert.ThrowsAsync<VaultException>(() => vault.Kv.UpdateAsync(key, config, long.MaxValue));
        Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);
        Assert.Equal("urn:vault-api:problem:cas-mismatch", error.ProblemType);
        var history = await vault.Kv.HistoryAsync(key, limit: 1);
        Assert.Equal("2", history.NextBefore);
        Assert.Equal(1, Assert.Single((await vault.Kv.HistoryAsync(key, 1, history.NextBefore)).Versions).Version);
        await vault.Kv.DeleteAsync(key);
        await Assert.ThrowsAsync<VaultException>(() => vault.Kv.ReadAsync(key));
        Assert.Equal(1, (await vault.Kv.ReadAsync(key, 1)).Metadata!.Version);
        await vault.Kv.UndeleteAsync(key, 2);
        await vault.Kv.DestroyAsync(key, 1);
        Assert.NotNull((await vault.Kv.HistoryAsync(key)).Versions.Last().DestroyedAt);
        foreach (var invalid in new[] { "../sys", "a//b", "/a", "a%2fb", "a?list=true", "a/.." })
            await Assert.ThrowsAsync<ArgumentException>(() => vault.Kv.ReadAsync(invalid));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vault.Kv.ReadAsync(key, cancellationToken: cancelled.Token));
    });

    [Fact]
    public Task SdkSeparatesSessionsAndPagesAudit() => WithInitializedVault(async (http, admin, _, _) =>
    {
        using var vault = new VaultClient(http, admin);
        using var worker = new VaultClient(http);
        var role = await vault.Auth.AppRole.CreateAsync("reader");
        var id = await vault.Auth.AppRole.IssueSecretIdAsync("reader");
        AssertNoSecret(id.SecretId, id.ToString());
        Assert.Equal(["reader"], await vault.Auth.AppRole.ListAsync());
        var session = await worker.Auth.AppRole.LoginAsync(role.RoleId, id.SecretId);
        AssertNoSecret(session.Token, session.ToString());
        const string key = "team/db";
        await vault.Kv.CreateAsync(key, new { value = 42 });
        var denied = await Assert.ThrowsAsync<VaultException>(() => worker.Kv.ReadAsync(key));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        await vault.Roles.CreateAsync("team");
        await vault.Policies.WriteAsync("db", [new("kv/team/*", ["read"])]);
        await vault.Roles.BindPolicyAsync("team", "db");
        await vault.Roles.BindSubjectAsync("team", new("approle", "reader"));
        Assert.Equal(["team"], (await vault.Auth.AppRole.GetAsync("reader")).Roles);
        Assert.Equal(42, (await worker.Kv.ReadAsync(key)).Data.GetProperty("value").GetInt32());
        await vault.Auth.AppRole.SetEnabledAsync("reader", false);
        var revoked = await Assert.ThrowsAsync<VaultException>(() => worker.Kv.ReadAsync(key));
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);

        await vault.Users.CreateAsync("reader");
        const string password = "sdk temporary fixture";
        await vault.Auth.Userpass.SetPasswordAsync("reader", password);
        Assert.True((await vault.Users.GetAsync("reader")).HasPassword);
        await worker.Auth.Userpass.LoginAsync("reader", password);
        Assert.False((await worker.System.GetCapabilitiesAsync()).Administrator);
        await vault.Auth.Userpass.DeletePasswordAsync("reader");
        await Assert.ThrowsAsync<VaultException>(() => worker.System.GetCapabilitiesAsync());
        var query = new AuditQuery(Limit: 1, Subject: "approle/reader", Path: "/v1/secrets/",
            From: DateTimeOffset.UnixEpoch.ToOffset(TimeSpan.FromHours(3)));
        var first = await vault.Audit.SearchAsync(query);
        Assert.NotNull(first.NextBefore);
        var next = await vault.Audit.SearchAsync(query with { Before = first.NextBefore, Through = first.Through });
        Assert.NotEqual(Assert.Single(first.Events).RequestId, Assert.Single(next.Events).RequestId);
        vault.ClearToken();
        await Assert.ThrowsAsync<VaultException>(() => vault.Users.ListAsync());
    });
}
