namespace Vault.Sdk;

public sealed class SystemClient
{
    private readonly VaultClient client;
    internal SystemClient(VaultClient client) => this.client = client;

    public Task<AccessRights> GetCapabilitiesAsync(string? path = null, bool directory = false, CancellationToken cancellationToken = default) =>
        client.JsonAsync<AccessRights>(HttpMethod.Get, "sys/capabilities" + Query.Build(("path", path), ("directory", directory)), cancellationToken);

    public Task<SealStatus> GetSealStatusAsync(CancellationToken cancellationToken = default) =>
        client.JsonAsync<SealStatus>(HttpMethod.Get, "sys/seal-status", cancellationToken,
            authenticated: false);

    public Task<Liveness> GetLivenessAsync(CancellationToken cancellationToken = default) =>
        client.JsonAsync<Liveness>(HttpMethod.Get, "sys/health/live", cancellationToken,
            authenticated: false);

    public Task<Readiness> GetReadinessAsync(CancellationToken cancellationToken = default) =>
        client.JsonAsync<Readiness>(HttpMethod.Get, "sys/health/ready", cancellationToken,
            authenticated: false, readiness: true);

    public Task<Initialization> InitializeAsync(string bootstrapToken, int shares, int threshold, CancellationToken cancellationToken = default) =>
        client.JsonAsync<Initialization>(HttpMethod.Post, "sys/init", cancellationToken,
            new { shares, threshold }, authenticated: false, header: ("X-Vault-Bootstrap-Token", bootstrapToken));

    public Task InitializeWithDeliveryAsync(string bootstrapToken, int threshold, IReadOnlyList<ShareRecipient> recipients, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Post, "sys/init/delivery", cancellationToken,
            new { threshold, recipients }, authenticated: false, header: ("X-Vault-Bootstrap-Token", bootstrapToken));

    public Task<SharePackage> GetSharePackageAsync(Guid recipientId, string retrievalToken, CancellationToken cancellationToken = default) =>
        client.JsonAsync<SharePackage>(HttpMethod.Get, $"sys/init/delivery/{recipientId:D}", cancellationToken,
            authenticated: false, header: ("X-Vault-Share-Token", retrievalToken));

    public Task AcknowledgeShareAsync(Guid recipientId, string retrievalToken, string proof, CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Post, $"sys/init/delivery/{recipientId:D}/ack", cancellationToken,
            new { proof }, authenticated: false, header: ("X-Vault-Share-Token", retrievalToken));

    public Task<SealStatus> UnsealAsync(string share, CancellationToken cancellationToken = default) =>
        client.JsonAsync<SealStatus>(HttpMethod.Post, "sys/unseal", cancellationToken,
            new { share }, authenticated: false);

    public Task SealAsync(CancellationToken cancellationToken = default) =>
        client.EmptyAsync(HttpMethod.Post, "sys/seal", cancellationToken);

    public Task<UserToken> BootstrapAdministratorAsync(string bootstrapToken, CancellationToken cancellationToken = default) =>
        client.JsonAsync<UserToken>(HttpMethod.Post, "sys/bootstrap-admin", cancellationToken,
            authenticated: false, header: ("X-Vault-Admin-Bootstrap-Token", bootstrapToken));

    public Task<UserToken> RecoverAdministratorAsync(IReadOnlyList<string> shares, CancellationToken cancellationToken = default) =>
        client.JsonAsync<UserToken>(HttpMethod.Post, "sys/generate-root", cancellationToken,
            new { shares }, authenticated: false);
}
