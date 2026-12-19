using System.ComponentModel.DataAnnotations;

namespace Vault.Api.Contracts.Requests.System;

public sealed record PostInitRequest(
    [Range(1, 255)] int Shares,
    [Range(1, 255)] int Threshold);
