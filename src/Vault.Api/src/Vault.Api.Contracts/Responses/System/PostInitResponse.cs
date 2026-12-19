namespace Vault.Api.Contracts.Responses.System;

public sealed record PostInitResponse(IReadOnlyList<string> UnsealShares);
