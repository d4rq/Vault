namespace Vault.Api.Contracts.Responses.System;

public sealed record PostUnsealResponse(bool Initialized, bool Sealed, int Shares, int Threshold, int Progress);
