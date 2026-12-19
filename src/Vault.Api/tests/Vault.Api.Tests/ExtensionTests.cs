using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Infrastructure.Services.Application;
using Vault.Api.Web;
using Xunit;

namespace Vault.Api.Tests;

// Only discovered by the test host that explicitly loads this assembly.
[ApiController]
public sealed class FixtureLoginController(VaultMutations mutations, VaultRequest vault) : ControllerBase
{
    [HttpPost("/v1/auth/fixture/login")]
    [VaultAccess(VaultAccessMode.Login, Challenge = "Vault-Fixture")]
    public IActionResult Login()
    {
        var issued = mutations.Login(vault.Operation, () =>
            new VerifiedLogin(new Subject("user", "reader"), SessionMethod.Userpass, TimeSpan.FromMinutes(1)));
        return Ok(new { issued.Token, issued.ExpiresAt });
    }
}

public sealed partial class AccessApiTests
{
    [Fact]
    public Task AlternateLoginUsesExistingUserAndMountAcl() => WithInitializedVault(async (client, admin, _, _) =>
    {
        const string login = "/v1/auth/fixture/login";
        const string user = "/v1/sys/users/reader";
        const string key = "/v1/secrets/plain/team/item";
        await Send(client, "POST", user, 201, token: admin);
        await Send(client, "PATCH", user, 204, new { enabled = false }, admin);
        using var rejected = await client.PostAsync(login, null);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Equal("Vault-Fixture", Assert.Single(rejected.Headers.WwwAuthenticate).Scheme);
        await Send(client, "PATCH", user, 204, new { enabled = true }, admin);
        using var session = JsonDocument.Parse(await Send(client, "POST", login, 200));
        var token = session.RootElement.GetProperty("token").GetString();
        await Send(client, "POST", "/v1/sys/roles/team", 201, token: admin);
        await SetPolicy(client, admin, "read", "create");
        await Send(client, "PUT", "/v1/sys/roles/team/policies/team", 204, token: admin);
        await Send(client, "PUT", "/v1/sys/subjects/user/reader/roles/team", 204, token: admin);
        var body = new { data = new { value = "fixture" } };
        await Send(client, "POST", key, 403, body, token);
        await Send(client, "GET", key, 403, token: token);
        await Send(client, "PUT", "/v1/sys/policies/team", 204,
            new { rules = new[] { new { path = "*", capabilities = new[] { "read", "create" } } } }, admin);
        using var request = new HttpRequestMessage(HttpMethod.Post, key) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var created = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.False(created.Headers.Contains("X-Vault-Secret-Version"));
        using var read = JsonDocument.Parse(await Send(client, "GET", key, 200, token: token));
        Assert.False(read.RootElement.TryGetProperty("metadata", out _));
        AssertSecretMatches("fixture", read.RootElement.GetProperty("data").GetProperty("value").GetString());
        await Send(client, "GET", key + "?version=1", 400, token: token);
        await Send(client, "GET", key + "?browse=true", 400, token: token);
        await Send(client, "POST", key, 400, new { body.data, cas = 0 }, token);
        await Send(client, "GET", "/v1/secret-versions/plain/team/item", 400, token: token);
        await Send(client, "GET", "/v1/secrets/kv/team/item", 404, token: token);
        await Send(client, "PATCH", user, 204, new { enabled = false }, admin);
        await Send(client, "GET", key, 401, token: token);
    }, configure: services =>
    {
        services.AddControllers().AddApplicationPart(typeof(FixtureLoginController).Assembly);
        services.AddSingleton<ISecretEngine, PlainEngine>();
    });

    private sealed class PlainEngine : ISecretEngine
    {
        private readonly Dictionary<string, JsonElement> _values = new();
        public string Mount => "plain";
        public void Create(string path, JsonElement data) => _values.Add(path, data.Clone());
        public JsonElement Read(string path) => _values[path];
        public void Update(string path, JsonElement data) => _values[path] = data.Clone();
        public void Delete(string path) => _values.Remove(path);
        public string[] List(string path) => throw new NotSupportedException();
    }
}
