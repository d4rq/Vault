namespace Vault.Api.Contracts.Responses.Auth;

public sealed record AppRoleResponse(string Name, string RoleId, bool Enabled, int TokenTtlSeconds);
public sealed record GetAppRoleResponse(string Name, string RoleId, bool Enabled, int TokenTtlSeconds,
    IReadOnlyList<string> Roles, IReadOnlyList<GetSecretIdResponse> SecretIds);
public sealed record GetSecretIdResponse(Guid Accessor, DateTimeOffset ExpiresAt, int RemainingUses);
public sealed record PostSecretIdResponse(string SecretId, Guid Accessor, DateTimeOffset ExpiresAt);
public sealed record PostAppRoleLoginResponse(string Token, DateTimeOffset ExpiresAt);
