namespace Vault.Api.Core.Entities;

public sealed record VaultSeal(int Shares, int Threshold, byte[] WrappedDataKey);
