namespace Vault.Api.Contracts.Responses.System;

public sealed record GetSealStatusResponse(bool Initialized, bool Sealed, int Shares, int Threshold, int Progress);
