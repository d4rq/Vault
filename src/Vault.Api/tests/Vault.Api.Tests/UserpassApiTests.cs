using System.Net;
using System.Net.Http.Json;
using Vault.Api.Contracts.Responses.Auth;
using Xunit;

namespace Vault.Api.Tests;

public sealed partial class AccessApiTests
{
    private const string PasswordPath = "/v1/auth/userpass/users/reader/password";
    private const string UserpassLogin = "/v1/auth/userpass/login";

    [Fact]
    public Task UserpassUsesExistingAclAndRevokesOnlyPasswordSessions()
    {
        var clock = new TestClock();
        return WithInitializedVault(async (client, admin, _, connection) =>
        {
            const string user = "/v1/sys/users/reader";
            const string key = "/v1/secrets/kv/team/item";
            var token = UserToken(await Send(client, "POST", user, 201, token: admin));
            var password = "  пример длинного пароля  ";
            var credentials = new { username = "reader", password };
            await Send(client, "PUT", PasswordPath, 403, new { password }, token);
            await Send(client, "PUT", PasswordPath, 400, new { password = "short" }, admin);
            await Send(client, "PUT", PasswordPath.Replace("reader", "admin"), 409, new { password }, admin);
            await Send(client, "PUT", PasswordPath, 204, new { password }, admin);
            var card = await Send(client, "GET", user, 200, token: admin);
            AssertNoSecret(password, card);
            Assert.Contains("\"hasPassword\":true", card);
            await Send(client, "POST", UserpassLogin, 401, new { username = "reader", password = password.Trim() });
            var issued = Deserialize<PostUserpassLoginResponse>(await Send(client, "POST", UserpassLogin, 200, credentials));
            Assert.Equal(clock.GetUtcNow().AddMinutes(15), issued.ExpiresAt);
            await Send(client, "POST", key, 201, new { data = new { } }, admin);
            await Send(client, "GET", key, 403, token: issued.Token);
            await Send(client, "POST", "/v1/sys/roles/team", 201, token: admin);
            await SetPolicy(client, admin, "read");
            await Send(client, "PUT", "/v1/sys/roles/team/policies/team", 204, token: admin);
            await Send(client, "PUT", "/v1/sys/subjects/user/reader/roles/team", 204, token: admin);
            await Send(client, "GET", key, 200, token: issued.Token);
            await Send(client, "PATCH", user, 204, new { enabled = false }, admin);
            await Send(client, "GET", key, 401, token: issued.Token);
            await Send(client, "POST", UserpassLogin, 401, credentials);
            await Send(client, "PATCH", user, 204, new { enabled = true }, admin);
            await Execute(connection, """
                CREATE TRIGGER RejectPasswordAudit BEFORE INSERT ON AuditEvents
                WHEN NEW.Path = '/v1/auth/userpass/users/reader/password'
                BEGIN SELECT RAISE(ABORT, 'forced audit failure'); END;
                """);
            await Send(client, "DELETE", PasswordPath, 500, token: admin);
            await Execute(connection, "DROP TRIGGER RejectPasswordAudit;");
            await Send(client, "GET", key, 200, token: issued.Token);
            var next = new { username = "reader", password = "replacement password" };
            await Send(client, "PUT", PasswordPath, 204, new { next.password }, admin);
            await Send(client, "GET", key, 401, token: issued.Token);
            await Send(client, "POST", UserpassLogin, 401, credentials);
            var current = Deserialize<PostUserpassLoginResponse>(await Send(client, "POST", UserpassLogin, 200, next));
            clock.Advance(900);
            await Send(client, "GET", key, 401, token: current.Token);
            var last = Deserialize<PostUserpassLoginResponse>(await Send(client, "POST", UserpassLogin, 200, next));
            await Send(client, "DELETE", PasswordPath, 204, token: admin);
            await Send(client, "GET", key, 401, token: last.Token);
            await Send(client, "POST", UserpassLogin, 401, next);
            await Send(client, "GET", key, 200, token: token);
        }, clock);
    }

    [Fact]
    public Task UserpassLimitsInvalidLogins() => WithInitializedVault(async (client, _, _, _) =>
    {
        var credentials = new { username = "unknown", password = "fixture" };
        for (var i = 0; i < 10; i++)
        {
            using var response = await client.PostAsJsonAsync(UserpassLogin, credentials);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Vault-Userpass", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
            Assert.Equal("urn:vault-api:problem:invalid-userpass-credentials", ProblemType(await response.Content.ReadAsStringAsync()));
        }
        Assert.Equal("urn:vault-api:problem:login-rate-limited",
            ProblemType(await Send(client, "POST", UserpassLogin, 429, credentials)));
    });
}
