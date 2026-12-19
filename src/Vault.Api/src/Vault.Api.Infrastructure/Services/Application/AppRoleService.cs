using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;
using Vault.Api.Infrastructure.Services;

namespace Vault.Api.Infrastructure.Services.Application;

public sealed class AppRoleService(IAppRoleStore roles, IAccessStore access, SessionService sessions, TimeProvider clock)
{
    internal (string RoleId, bool Enabled, int TokenTtlSeconds) Create(string name, int tokenTtlSeconds)
    {
        VaultPaths.Name(name);
        ValidateTtl(tokenTtlSeconds, 3600, "Token TTL");
        var roleId = SessionService.NewCredential();
        access.AddSubject(new Subject("approle", name));
        roles.AddRole(name, roleId, tokenTtlSeconds);
        return (roleId, true, tokenTtlSeconds);
    }

    public string[] List() => roles.ListRoles();

    public (string RoleId, bool Enabled, int TokenTtlSeconds, string[] Roles, ActiveSecretId[] SecretIds) Get(string name)
    {
        var role = roles.GetRole(VaultPaths.Name(name));
        return (role.RoleId, role.Enabled, role.TokenTtlSeconds, access.GetSubjectRoles(new Subject("approle", name)),
            roles.ListActiveSecretIds(name, clock.GetUtcNow()));
    }

    internal void SetEnabled(string name, bool enabled)
    {
        roles.SetEnabled(VaultPaths.Name(name), enabled);
        if (!enabled) sessions.RevokeAll(new Subject("approle", name));
    }

    internal (string SecretId, Guid Accessor, DateTimeOffset ExpiresAt) IssueSecretId(string name, int ttlSeconds, int maxUses)
    {
        VaultPaths.Name(name);
        ValidateTtl(ttlSeconds, 86400, "SecretID TTL");
        if (maxUses is < 1 or > 1000)
            throw new AccessException(AccessError.Invalid, "SecretID maxUses must be between 1 and 1000.");
        var secretId = SessionService.NewCredential();
        var accessor = Guid.NewGuid();
        var expiresAt = clock.GetUtcNow().AddSeconds(ttlSeconds);
        roles.AddSecretId(name, accessor, SessionService.Hash(secretId), expiresAt, maxUses);
        return (secretId, accessor, expiresAt);
    }

    internal void RevokeSecretId(string name, Guid accessor) => roles.RevokeSecretId(VaultPaths.Name(name), accessor, clock.GetUtcNow());

    internal VerifiedLogin Verify(string roleId, string secretId)
    {
        if (!SessionService.IsCredential(roleId) || !SessionService.IsCredential(secretId))
            throw InvalidCredentials();
        var verified = roles.ConsumeSecretId(roleId, SessionService.Hash(secretId), clock.GetUtcNow())
            ?? throw InvalidCredentials();
        return new(verified.Subject, SessionMethod.AppRole, TimeSpan.FromSeconds(verified.TokenTtlSeconds));
    }

    private static AccessException InvalidCredentials() =>
        new(AccessError.Unauthorized, "Invalid AppRole credentials.", "invalid-approle-credentials");

    private static void ValidateTtl(int ttl, int max, string name)
    {
        if (ttl < 1 || ttl > max)
            throw new AccessException(AccessError.Invalid, $"{name} must be between 1 and {max} seconds.");
    }
}
