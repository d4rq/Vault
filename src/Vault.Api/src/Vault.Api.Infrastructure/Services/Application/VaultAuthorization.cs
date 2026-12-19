using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;

namespace Vault.Api.Infrastructure.Services.Application;

public enum VaultAccessMode { System, Bootstrap, Quorum, Login, Authenticated, Administrator }

public sealed record VaultOperation(VaultAccessMode Mode, string? Bearer, string Method, string Path, string RequestId)
{
    public override string ToString() => $"{Method} {Path}";
}

public sealed class VaultAuthorization(IVaultBarrier barrier, SessionService sessions, AccessService access)
{
    public Subject? Authenticate(VaultOperation operation)
    {
        if (operation.Mode == VaultAccessMode.System) return null;
        if (barrier.GetStatus().Sealed) throw new VaultException(VaultError.Sealed, "Vault is sealed.");
        if (operation.Mode is VaultAccessMode.Bootstrap or VaultAccessMode.Quorum or VaultAccessMode.Login) return null;
        return (operation.Bearer is { } credential ? sessions.Authenticate(credential) : null)
            ?? throw new AccessException(AccessError.Unauthorized, "A valid bearer credential is required.", "invalid-bearer");
    }

    public void Authorize(VaultOperation operation, Subject? subject)
    {
        if (operation.Mode == VaultAccessMode.Administrator && (subject is null || !access.IsAdministrator(subject)))
            throw new AccessException(AccessError.Forbidden, "Administrator access is required.", "administrator-required");
    }
}
