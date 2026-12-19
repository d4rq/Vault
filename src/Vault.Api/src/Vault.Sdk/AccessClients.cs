using static Vault.Sdk.VaultClient;

namespace Vault.Sdk;

public sealed class UsersClient
{
    private readonly VaultClient client;
    internal UsersClient(VaultClient client) => this.client = client;

    public async Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default) =>
        (await client.JsonAsync<NamesResponse>(HttpMethod.Get, "sys/users", cancellationToken).ConfigureAwait(false)).Names;

    public Task<User> GetAsync(string name, CancellationToken cancellationToken = default) =>
        client.JsonAsync<User>(HttpMethod.Get, $"sys/users/{Name(name)}", cancellationToken);

    public Task<UserToken> CreateAsync(string name, CancellationToken cancellationToken = default) =>
        client.JsonAsync<UserToken>(HttpMethod.Post, $"sys/users/{Name(name)}", cancellationToken);

    public Task UpdateAsync(string name, bool? enabled = null, IReadOnlyDictionary<string, string>? metadata = null, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Patch, $"sys/users/{Name(name)}", cancellationToken,
            new { enabled, metadata });

    public Task DeleteAsync(string name, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Delete, $"sys/users/{Name(name)}", cancellationToken);

    public Task<UserToken> RotateTokenAsync(string name, CancellationToken cancellationToken = default) =>
        client.JsonAsync<UserToken>(HttpMethod.Post, $"sys/users/{Name(name)}/token/rotate", cancellationToken);

    public Task RevokeTokenAsync(string name, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Post, $"sys/users/{Name(name)}/token/revoke", cancellationToken);
}

public sealed class RolesClient
{
    private readonly VaultClient client;
    internal RolesClient(VaultClient client) => this.client = client;

    public async Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default) =>
        (await client.JsonAsync<NamesResponse>(HttpMethod.Get, "sys/roles", cancellationToken).ConfigureAwait(false)).Names;

    public Task<Role> GetAsync(string name, CancellationToken cancellationToken = default) =>
        client.JsonAsync<Role>(HttpMethod.Get, $"sys/roles/{Name(name)}", cancellationToken);

    public Task CreateAsync(string name, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Post, $"sys/roles/{Name(name)}", cancellationToken);

    public Task UpdateAsync(string name, string description, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Patch, $"sys/roles/{Name(name)}", cancellationToken,
            new { description });

    public Task DeleteAsync(string name, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Delete, $"sys/roles/{Name(name)}", cancellationToken);

    public Task BindPolicyAsync(string role, string policy, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Put, $"sys/roles/{Name(role)}/policies/{Name(policy)}", cancellationToken);

    public Task BindSubjectAsync(string role, Subject subject, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Put, $"sys/subjects/{Name(subject.Type)}/{Name(subject.Name)}/roles/{Name(role)}", cancellationToken);

    public Task UnbindPolicyAsync(string role, string policy, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Delete, $"sys/roles/{Name(role)}/policies/{Name(policy)}", cancellationToken);

    public Task UnbindSubjectAsync(string role, Subject subject, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Delete, $"sys/subjects/{Name(subject.Type)}/{Name(subject.Name)}/roles/{Name(role)}", cancellationToken);
}

public sealed class PoliciesClient
{
    private readonly VaultClient client;
    internal PoliciesClient(VaultClient client) => this.client = client;

    public async Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default) =>
        (await client.JsonAsync<NamesResponse>(HttpMethod.Get, "sys/policies", cancellationToken).ConfigureAwait(false)).Names;

    public Task<Policy> GetAsync(string name, CancellationToken cancellationToken = default) =>
        client.JsonAsync<Policy>(HttpMethod.Get, $"sys/policies/{Name(name)}", cancellationToken);

    public Task WriteAsync(string name, IReadOnlyList<PolicyRule> rules, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Put, $"sys/policies/{Name(name)}", cancellationToken,
            new { rules });

    public Task DeleteAsync(string name, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Delete, $"sys/policies/{Name(name)}", cancellationToken);
}
