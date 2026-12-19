using Vault.Api.Core.Entities;

namespace Vault.Api.Core.Abstractions;

public interface IAppRoleStore
{
    string[] ListRoles();
    ActiveSecretId[] ListActiveSecretIds(string name, DateTimeOffset now);
    void AddRole(string name, string roleId, int tokenTtlSeconds);
    (string RoleId, bool Enabled, int TokenTtlSeconds) GetRole(string name);
    void SetEnabled(string name, bool enabled);
    void AddSecretId(string name, Guid accessor, string hash, DateTimeOffset expiresAt, int uses);
    void RevokeSecretId(string name, Guid accessor, DateTimeOffset now);
    (Subject Subject, int TokenTtlSeconds)? ConsumeSecretId(string roleId, string hash, DateTimeOffset now);
}
