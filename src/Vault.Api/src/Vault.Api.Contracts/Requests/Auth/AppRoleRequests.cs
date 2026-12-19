using System.ComponentModel.DataAnnotations;

namespace Vault.Api.Contracts.Requests.Auth;

public sealed record PostAppRoleRequest(int TokenTtlSeconds = 900);
public sealed record PatchAppRoleRequest([Required] bool? Enabled);
public sealed record PostSecretIdRequest(int TtlSeconds = 3600, int MaxUses = 1);
public sealed record PostAppRoleLoginRequest(string RoleId, string SecretId);
