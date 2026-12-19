using System.ComponentModel.DataAnnotations;

namespace Vault.Api.Contracts.Requests.Access;

public sealed record PutPolicyRequest([Required, MaxLength(128)] PolicyRuleRequest[] Rules);
public sealed record PolicyRuleRequest([Required, StringLength(514)] string Path,
    [Required, MinLength(1), MaxLength(5)] string[] Capabilities);
