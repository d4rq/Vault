using System.ComponentModel.DataAnnotations;

namespace Vault.Api.Contracts.Requests.System;

public sealed record PostGenerateRootRequest([Required, MinLength(1), MaxLength(255)] string[] Shares);
