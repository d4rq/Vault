namespace Vault.Api.Core.Entities;

public sealed record SealStatus(bool Initialized, bool Sealed, int Shares, int Threshold, int Progress);
