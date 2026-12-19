using static Vault.Sdk.VaultClient;

namespace Vault.Sdk;

public sealed class AuthClient
{
    private readonly VaultClient client;
    internal AuthClient(VaultClient client)
    {
        this.client = client;
        AppRole = new(client, this);
        Userpass = new(client, this);
    }

    public AppRoleClient AppRole { get; }
    public UserpassClient Userpass { get; }

    internal async Task<Session> LoginAsync(string path, object credentials, CancellationToken cancellationToken)
    {
        var session = await client.JsonAsync<Session>(HttpMethod.Post, path, cancellationToken, credentials,
            authenticated: false).ConfigureAwait(false);
        client.SetToken(session.Token);
        return session;
    }
}

public sealed class AppRoleClient
{
    private readonly VaultClient client;
    private readonly AuthClient auth;
    internal AppRoleClient(VaultClient client, AuthClient auth)
    {
        this.client = client;
        this.auth = auth;
    }

    public Task<Session> LoginAsync(string roleId, string secretId, CancellationToken cancellationToken = default) =>
        auth.LoginAsync("auth/approle/login", new { roleId, secretId }, cancellationToken);

    public async Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default) =>
        (await client.JsonAsync<NamesResponse>(HttpMethod.Get, "auth/approle/roles", cancellationToken).ConfigureAwait(false)).Names;

    public Task<AppRole> CreateAsync(string name, int tokenTtlSeconds = 900, CancellationToken cancellationToken = default) =>
        client.JsonAsync<AppRole>(HttpMethod.Post, $"auth/approle/roles/{Name(name)}", cancellationToken,
            new { tokenTtlSeconds });

    public Task<AppRoleDetails> GetAsync(string name, CancellationToken cancellationToken = default) =>
        client.JsonAsync<AppRoleDetails>(HttpMethod.Get, $"auth/approle/roles/{Name(name)}", cancellationToken);

    public Task SetEnabledAsync(string name, bool enabled, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Patch, $"auth/approle/roles/{Name(name)}", cancellationToken,
            new { enabled });

    public Task<IssuedSecretId> IssueSecretIdAsync(string name, int ttlSeconds = 3600, int maxUses = 1, CancellationToken cancellationToken = default) =>
        client.JsonAsync<IssuedSecretId>(HttpMethod.Post, $"auth/approle/roles/{Name(name)}/secret-ids", cancellationToken,
            new { ttlSeconds, maxUses });

    public Task RevokeSecretIdAsync(string name, Guid accessor, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Delete, $"auth/approle/roles/{Name(name)}/secret-ids/{accessor:D}", cancellationToken);
}

public sealed class UserpassClient
{
    private readonly VaultClient client;
    private readonly AuthClient auth;
    internal UserpassClient(VaultClient client, AuthClient auth)
    {
        this.client = client;
        this.auth = auth;
    }

    public Task<Session> LoginAsync(string username, string password, CancellationToken cancellationToken = default) =>
        auth.LoginAsync("auth/userpass/login", new { username, password }, cancellationToken);

    public Task SetPasswordAsync(string name, string password, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Put, $"auth/userpass/users/{Name(name)}/password", cancellationToken,
            new { password });

    public Task DeletePasswordAsync(string name, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Delete, $"auth/userpass/users/{Name(name)}/password", cancellationToken);
}
