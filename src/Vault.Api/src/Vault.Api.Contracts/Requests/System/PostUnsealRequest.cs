using System.ComponentModel.DataAnnotations;

namespace Vault.Api.Contracts.Requests.System;

public sealed record PostUnsealRequest([Required, StringLength(44, MinimumLength = 44)] string Share);
