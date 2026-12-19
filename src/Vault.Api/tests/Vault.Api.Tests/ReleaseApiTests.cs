using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Vault.Api.Contracts.Responses.System;
using Vault.Api.Data.Sqlite;
using Xunit;

namespace Vault.Api.Tests;

public sealed partial class AccessApiTests
{
    [Fact]
    public Task PublishedContractMatchesKeyHttpResponses() => WithInitializedVault(async (client, admin, _, _) =>
    {
        using var contract = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var spec = contract.RootElement;
        var ids = spec.GetProperty("paths").EnumerateObject().SelectMany(path => path.Value.EnumerateObject())
            .Select(operation => operation.Value.GetProperty("operationId").GetString()).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        const string key = "/v1/secrets/kv/team/nested/api";
        const string pathTemplate = "/v1/secrets/{mount}/{path}";

        await Check("POST", key, pathTemplate, 201, """{"data":{"n":9007199254740993},"cas":"000"}""", version: "1");
        await Check("POST", key, pathTemplate, 409, """{"data":{},"cas":null}""", problem: "secret-exists");
        var casSchema = spec.GetProperty("components").GetProperty("schemas").GetProperty("WriteSecretRequest")
            .GetProperty("properties").GetProperty("cas").GetProperty("oneOf");
        Assert.Equal(0L, casSchema[0].GetProperty("minimum").GetInt64());
        Assert.Equal(long.MaxValue, casSchema[0].GetProperty("maximum").GetInt64());
        var casPattern = casSchema[1].GetProperty("pattern").GetString()!;
        foreach (var (value, status, matchesPattern) in new (string, int, bool?)[]
        {
            ("-1", 400, null), ("0", 409, null), ("-0", 409, null),
            ("9223372036854775807", 409, null), ("9223372036854775808", 400, null),
            ("1.0", 400, null), ("1e0", 400, null),
            ("\"-1\"", 400, false), ("\"0\"", 409, true), ("\"-000\"", 409, true),
            ("\"9223372036854775807\"", 409, true), ("\"9223372036854775808\"", 400, true),
            ("\"+0009223372036854775807\"", 409, true), ("\"+0009223372036854775808\"", 400, true),
            ("\" 1\"", 400, false), ("\"1 \"", 400, false), ("\"1\\n\"", 400, false),
            ("\"1.0\"", 400, false), ("\"1e0\"", 400, false), ("\"１\"", 400, false),
            ("\"+\"", 400, false), ("\"\"", 400, false)
        })
        {
            if (matchesPattern is { } matches)
                Assert.Equal(matches, System.Text.RegularExpressions.Regex.IsMatch(JsonSerializer.Deserialize<string>(value)!, casPattern));
            await Check("PUT", key, pathTemplate, status, $$"""{"data":{},"cas":{{value}}}""",
                problem: status == 409 ? "cas-mismatch" : "invalid-request");
        }
        await Check("PUT", key, pathTemplate, 204, """{"data":{},"cas":"+1"}""", version: "2");
        await Check("PUT", key, pathTemplate, 204, """{"data":{},"cas":2}""", version: "3");
        await Check("PUT", key, pathTemplate, 204, """{"data":{},"cas":null}""", version: "4");
        await Check("PUT", key, pathTemplate, 204, """{"data":{}}""", version: "5");
        var first = await Check("GET", key + "?version=1", pathTemplate, 200);
        Assert.True(first.GetProperty("data").GetProperty("n").GetInt64() == 9007199254740993, "KV JSON lost numeric precision.");
        Assert.Equal(1, first.GetProperty("metadata").GetProperty("version").GetInt64());
        const string parent = "/v1/secrets/kv/team/nested";
        foreach (var (method, query) in new[] { ("LIST", ""), ("GET", "?list=true"), ("GET", "?browse=true") })
        {
            var listed = await Check(method, parent + query, pathTemplate, 200);
            Assert.Equal("api", listed.GetProperty("keys")[0].GetString());
        }
        await Check("GET", key, pathTemplate, 401, problem: "invalid-bearer", authenticated: false);
        await Check("DELETE", key, pathTemplate, 204);
        await Check("GET", key, pathTemplate, 404, problem: "version-unavailable");

        const string login = "/v1/auth/approle/login";
        await Check("POST", login, login, 401, """{"roleId":"invalid","secretId":"invalid"}""",
            problem: "invalid-approle-credentials", authenticated: false);
        const string seal = "/v1/sys/seal";
        await Check("POST", seal, seal, 204);
        await Check("GET", key, pathTemplate, 503, problem: "sealed");

        async Task<JsonElement> Check(string method, string uri, string template, int status, string? body = null, string? version = null,
            string? problem = null, bool authenticated = true)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), uri);
            if (authenticated) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admin);
            if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request);
            Assert.Equal((HttpStatusCode)status, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore == true);
            var methodKey = method == "LIST" ? "x-vault-list" : method.ToLowerInvariant();
            var described = Resolve(spec.GetProperty("paths").GetProperty(template).GetProperty(methodKey)
                .GetProperty("responses").GetProperty(status.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            var versionHeader = response.Headers.TryGetValues("X-Vault-Secret-Version", out var versions);
            Assert.Equal(version is not null, versionHeader);
            if (versionHeader)
            {
                Assert.Equal(version, Assert.Single(versions!));
                Assert.False(described.GetProperty("headers").GetProperty("X-Vault-Secret-Version").GetProperty("required").GetBoolean());
            }

            var text = await response.Content.ReadAsStringAsync();
            if (!described.TryGetProperty("content", out var content))
            {
                Assert.True(text.Length == 0, "An empty response contained a body.");
                return default;
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            Assert.NotNull(mediaType);
            var schema = content.GetProperty(mediaType).GetProperty("schema");
            using var document = JsonDocument.Parse(text);
            var json = document.RootElement;
            if (problem is not null)
            {
                Assert.Equal("application/problem+json", mediaType);
                var type = "urn:vault-api:problem:" + problem;
                Assert.Equal(type, json.GetProperty("type").GetString());
                Assert.Equal(status, json.GetProperty("status").GetInt32());
                Assert.True(!string.IsNullOrEmpty(json.GetProperty("detail").GetString()));
                Assert.Contains(schema.GetProperty("allOf")[1].GetProperty("properties").GetProperty("type")
                    .GetProperty("enum").EnumerateArray(), value => value.GetString() == type);
                if (problem is "invalid-bearer" or "invalid-approle-credentials")
                {
                    Assert.Equal(problem == "invalid-bearer" ? "Bearer" : "Vault-AppRole",
                        Assert.Single(response.Headers.WwwAuthenticate).Scheme);
                    Assert.True(described.GetProperty("headers").GetProperty("WWW-Authenticate").GetProperty("required").GetBoolean());
                }
            }
            return json.Clone();
        }

        JsonElement Resolve(JsonElement value)
        {
            if (!value.TryGetProperty("$ref", out var reference)) return value;
            value = spec;
            foreach (var segment in reference.GetString()![2..].Split('/'))
                value = value.GetProperty(segment);
            return value;
        }
    });

    [Fact]
    public Task OnlineSnapshotRestoresVersionsAclAndSessionState() => WithInitializedVault(async (client, admin, shares, connection) =>
    {
        using var directory = new TestDirectory();
        var restoredConnection = directory.Connection("restored");
        await Execute(connection, "PRAGMA journal_mode=WAL");
        await using var source = new SqliteConnection(connection);
        await source.OpenAsync();
        const string key = "/v1/secrets/kv/team/item";
        const string outside = "/v1/secrets/kv/private/item";
        const string user = "/v1/sys/users/reader";
        const string binding = "/v1/sys/subjects/user/reader/roles/team";
        await Send(client, "POST", key, 201, new { data = new { value = "snapshot-old" } }, admin);
        await Send(client, "PUT", key, 204, new { data = new { value = "snapshot-latest" } }, admin);
        await Send(client, "POST", outside, 201, new { data = new { value = "outside-acl" } }, admin);
        var revokedBefore = UserToken(await Send(client, "POST", user, 201, token: admin));
        var atSnapshot = UserToken(await Send(client, "POST", user + "/token/rotate", 200, token: admin));
        await Send(client, "POST", "/v1/sys/roles/team", 201, token: admin);
        await SetPolicy(client, admin, "read");
        await Send(client, "PUT", "/v1/sys/roles/team/policies/team", 204, token: admin);
        await Send(client, "PUT", binding, 204, token: admin);

        await using (var destination = new SqliteConnection(restoredConnection))
        {
            await destination.OpenAsync();
            source.BackupDatabase(destination);
            await using var check = destination.CreateCommand();
            check.CommandText = "PRAGMA integrity_check";
            Assert.Equal("ok", await check.ExecuteScalarAsync());
        }

        await Send(client, "DELETE", binding, 204, token: admin);
        await Send(client, "DELETE", "/v1/secret-versions/kv/1/team/item", 204, token: admin);
        var afterSnapshot = UserToken(await Send(client, "POST", user + "/token/rotate", 200, token: admin));
        var afterAdmin = UserToken(await Send(client, "POST", "/v1/sys/users/admin/token/rotate", 200, token: admin));
        await Send(client, "GET", "/v1/sys/capabilities", 401, token: atSnapshot);
        await Send(client, "GET", "/v1/sys/capabilities", 200, token: afterAdmin);

        using var host = new VaultHost(restoredConnection);
        using var restored = Start(host, out var startup);
        Assert.True(startup.Length == 0, "Restoration generated unexpected bootstrap credentials.");
        await Send(restored, "GET", key, 503, token: atSnapshot);
        await Unseal(restored, shares);
        AssertSecretMatches("snapshot-old", SecretValue(await Send(restored, "GET", key + "?version=1", 200, token: atSnapshot)));
        AssertSecretMatches("snapshot-latest", SecretValue(await Send(restored, "GET", key, 200, token: atSnapshot)));
        await Send(restored, "GET", outside, 403, token: atSnapshot);
        await Send(restored, "GET", key, 401, token: revokedBefore);
        await Send(restored, "GET", key, 401, token: afterSnapshot);
        await Send(restored, "GET", "/v1/sys/users", 401, token: afterAdmin);
        await Send(restored, "GET", "/v1/sys/users", 200, token: admin);
    });

    [Fact]
    public Task AuditFailuresPreserveDenialsAndOperatorOutcomesButWithholdReads() =>
        WithInitializedVault(async (client, admin, shares, connection) =>
        {
            const string key = "/v1/secrets/kv/team/audited";
            const string value = "protected-audit-fixture";
            await Send(client, "POST", key, 201, new { data = new { value } }, admin);
            var user = UserToken(await Send(client, "POST", "/v1/sys/users/reader", 201, token: admin));
            await Execute(connection, """
                CREATE TRIGGER RejectAllAudit BEFORE INSERT ON AuditEvents
                BEGIN SELECT RAISE(ABORT, 'forced audit failure'); END;
                """);

            await Send(client, "GET", "/v1/sys/health/live", 200);
            await Send(client, "GET", "/v1/sys/health/ready", 200);
            var withheld = await Send(client, "GET", key, 500, token: admin);
            Assert.Equal("urn:vault-api:problem:audit-unavailable", ProblemType(withheld));
            AssertNoSecret(value, withheld);
            Assert.Equal("urn:vault-api:problem:capability-denied", ProblemType(await Send(client, "GET", key, 403, token: user)));
            Assert.Equal("urn:vault-api:problem:invalid-bearer", ProblemType(await Send(client, "GET", key, 401)));
            var rotate = await Send(client, "POST", "/v1/sys/users/admin/token/rotate", 500, token: admin);
            Assert.Equal("urn:vault-api:problem:audit-unavailable", ProblemType(rotate));
            AssertNoSecret("\"token\"", rotate);
            // Seal is effective even without its audit record and confirms that rotation left this token valid.
            await Send(client, "POST", "/v1/sys/seal", 204, token: admin);
            await Send(client, "GET", key, 503, token: admin);
            await Send(client, "GET", "/v1/sys/seal-status", 200);
            await Unseal(client, shares);
            await Execute(connection, "DROP TRIGGER RejectAllAudit;");
            await Send(client, "GET", key, 200, token: admin);
        });

    [Fact]
    public Task DeferredReadSnapshotDoesNotReserveSqliteWriter() => WithInitializedVault(async (client, admin, _, connection) =>
    {
        await Execute(connection, "PRAGMA journal_mode=WAL");
        var options = new DbContextOptionsBuilder<VaultDbContext>().UseSqlite(connection).Options;
        await using var db = new VaultDbContext(options);
        var store = new SqliteAccessStore(db);
        using (new SqliteVaultUnitOfWork(db).BeginRead())
        {
            Assert.DoesNotContain("new-reader", store.ListUsers());
            await Send(client, "POST", "/v1/sys/users/new-reader", 201, token: admin);
            Assert.DoesNotContain("new-reader", store.ListUsers());
        }
        Assert.Contains("new-reader", store.ListUsers());
    });

    [Fact]
    public Task AdministratorCanSealWhileSqliteWriterReservationIsUnavailable() =>
        WithInitializedVault(async (client, admin, _, connection) =>
        {
            const string seal = "/v1/sys/seal";
            var user = UserToken(await Send(client, "POST", "/v1/sys/users/seal-reader", 201, token: admin));
            var currentAdmin = UserToken(await Send(client, "POST", "/v1/sys/users/admin/token/rotate", 200, token: admin));
            Assert.Equal("urn:vault-api:problem:invalid-bearer", ProblemType(await Send(client, "POST", seal, 401)));
            Assert.Equal("urn:vault-api:problem:invalid-bearer", ProblemType(await Send(client, "POST", seal, 401, token: admin)));
            Assert.Equal("urn:vault-api:problem:administrator-required", ProblemType(await Send(client, "POST", seal, 403, token: user)));
            Assert.False(Deserialize<GetSealStatusResponse>(await Send(client, "GET", "/v1/sys/seal-status", 200)).Sealed);

            await using var db = new SqliteConnection(connection);
            await db.OpenAsync();
            using (db.BeginTransaction(deferred: false))
            {
                await Send(client, "GET", "/v1/sys/health/live", 200).WaitAsync(TimeSpan.FromSeconds(2));
                await Send(client, "POST", seal, 204, token: currentAdmin);
            }

            Assert.True(Deserialize<GetSealStatusResponse>(await Send(client, "GET", "/v1/sys/seal-status", 200)).Sealed);
            await Send(client, "GET", "/v1/sys/users", 503, token: currentAdmin);
        });

    [Fact]
    public Task AdministratorRotationAndSealWithOldTokenAreSerialized() =>
        WithInitializedVault(async (client, admin, _, _) =>
        {
            using var start = new Barrier(2);
            var seal = Attempt("/v1/sys/seal");
            var rotate = Attempt("/v1/sys/users/admin/token/rotate");
            await Task.WhenAll(seal, rotate);

            var status = Deserialize<GetSealStatusResponse>(await Send(client, "GET", "/v1/sys/seal-status", 200));
            Assert.Equal(status.Sealed ? (204, 503) : (401, 200), (await seal, await rotate));

            Task<int> Attempt(string path) => Task.Run(async () =>
            {
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(10)));
                using var request = new HttpRequestMessage(HttpMethod.Post, path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admin);
                using var response = await client.SendAsync(request);
                return (int)response.StatusCode;
            });
        });

    [Fact]
    public async Task InitializationReturnsOneTimeSharesEvenWhenAuditFails()
    {
        using var directory = new TestDirectory();
        var connection = directory.Connection("init-audit");
        using var host = new VaultHost(connection);
        using var client = Start(host, out var startup);
        await Execute(connection, """
            CREATE TRIGGER RejectInitAudit BEFORE INSERT ON AuditEvents
            WHEN NEW.Path = '/v1/sys/init'
            BEGIN SELECT RAISE(ABORT, 'forced audit failure'); END;
            """);
        var header = ("X-Vault-Bootstrap-Token", BootstrapToken(startup, "Vault bootstrap token"));
        var initialized = await Send(client, "POST", "/v1/sys/init", 200, new { shares = 3, threshold = 2 }, header: header);
        var shares = Deserialize<PostInitResponse>(initialized).UnsealShares;
        Assert.True(shares.Count == 3, "Initialization lost its one-time output.");
        var repeated = await Send(client, "POST", "/v1/sys/init", 409, new { shares = 3, threshold = 2 }, header: header);
        Assert.Equal("urn:vault-api:problem:already-initialized", ProblemType(repeated));
        foreach (var share in shares) AssertNoSecret(share, repeated);
        await Unseal(client, shares);
    }

    [Fact]
    public async Task ShareDeliverySurvivesDiscardedInitResponseAndRestart()
    {
        const string route = "/v1/sys/init/delivery";
        const string packageHeader = "X-Vault-Share-Token";
        using var directory = new TestDirectory();
        var connection = directory.Connection("delivery");
        using var keyA = RSA.Create(2048);
        using var keyB = RSA.Create(2048);
        using var keyC = RSA.Create(2048);
        var keys = new[] { keyA, keyB, keyC };
        var recipients = keys.Select(key => new
        {
            id = Guid.NewGuid(),
            publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
            retrievalToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))
        }).ToArray();
        var body = new { threshold = 2, recipients };
        byte[] firstPackage;
        string bootstrap;
        using (var host = new VaultHost(connection))
        using (var client = Start(host, out var startup))
        {
            bootstrap = BootstrapToken(startup, "Vault bootstrap token");
            await Send(client, "GET", "/v1/sys/health/live", 200);
            await Send(client, "GET", "/v1/sys/health/ready", 503);
            await Execute(connection, """
                CREATE TRIGGER RejectPackage BEFORE INSERT ON InitSharePackages
                BEGIN SELECT RAISE(ABORT, 'forced package failure'); END;
                """);
            await Send(client, "POST", route, 500, body, header: ("X-Vault-Bootstrap-Token", bootstrap));
            Assert.False(Deserialize<GetSealStatusResponse>(await Send(client, "GET", "/v1/sys/seal-status", 200)).Initialized);
            await Send(client, "GET", $"{route}/{recipients[0].id}", 404,
                header: (packageHeader, recipients[0].retrievalToken));
            await Execute(connection, "DROP TRIGGER RejectPackage;");

            using (var init = new HttpRequestMessage(HttpMethod.Post, route) { Content = JsonContent.Create(body) })
            {
                init.Headers.Add("X-Vault-Bootstrap-Token", bootstrap);
                using var discarded = await client.SendAsync(init, HttpCompletionOption.ResponseHeadersRead);
                Assert.Equal(HttpStatusCode.NoContent, discarded.StatusCode);
            }
            firstPackage = (await Package(client, 0)).Ciphertext;
        }

        using var restarted = new VaultHost(connection);
        using var after = Start(restarted, out _);
        await Send(after, "POST", route, 409, body, header: ("X-Vault-Bootstrap-Token", bootstrap));
        var encrypted = await Package(after, 0);
        Assert.Equal(firstPackage, encrypted.Ciphertext);
        Assert.Equal("RSA-OAEP-256", encrypted.Algorithm);
        await Send(after, "GET", $"{route}/{recipients[0].id}", 404, header: (packageHeader, recipients[1].retrievalToken));
        for (var i = 0; i < 2; i++)
        {
            var recipient = recipients[i];
            var ciphertext = (await Package(after, i)).Ciphertext;
            var plaintext = keys[i].Decrypt(ciphertext, RSAEncryptionPadding.OaepSHA256);
            try
            {
                Assert.Equal(65, plaintext.Length);
                var share = Convert.ToBase64String(plaintext.AsSpan(0, 33));
                var proof = Convert.ToHexStringLower(plaintext.AsSpan(33));
                var ack = $"{route}/{recipient.id}/ack";
                await Send(after, "POST", ack, 404, new { proof = new string('0', 64) },
                    header: (packageHeader, recipient.retrievalToken));
                for (var retry = 0; retry < 2; retry++)
                    await Send(after, "POST", ack, 204, new { proof }, header: (packageHeader, recipient.retrievalToken));
                await Send(after, "GET", $"{route}/{recipient.id}", 404, header: (packageHeader, recipient.retrievalToken));
                var status = Deserialize<GetSealStatusResponse>(await Send(after, "POST", "/v1/sys/unseal", 200, new { share }));
                Assert.Equal(i == 0, status.Sealed);
            }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
        }
        await Send(after, "GET", "/v1/sys/health/ready", 200);
        Assert.NotEmpty((await Package(after, 2)).Ciphertext);

        async Task<GetInitSharePackageResponse> Package(HttpClient client, int i) =>
            Deserialize<GetInitSharePackageResponse>(await Send(client, "GET", $"{route}/{recipients[i].id}", 200,
                header: (packageHeader, recipients[i].retrievalToken)));
    }

    private static string? ProblemType(string text)
    {
        using var parsed = JsonDocument.Parse(text);
        return parsed.RootElement.GetProperty("type").GetString();
    }
}
