namespace Vault.Api.Core.Exceptions;

public enum VaultError
{
    AlreadyInitialized,
    NotInitialized,
    Sealed,
    InvalidBootstrapToken,
    InvalidSealParameters,
    InvalidShare,
    InvalidShareSet
}

public sealed class VaultException(VaultError error, string message) : Exception(message)
{
    public VaultError Error { get; } = error;
}
