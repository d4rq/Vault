using System.ComponentModel.DataAnnotations;

namespace Vault.Api.Contracts.Requests.Access;

public sealed record PatchUserRequest(bool? Enabled, Dictionary<string, string>? Metadata);
public sealed record PatchRoleRequest([Required(AllowEmptyStrings = true), StringLength(512)] string Description);
