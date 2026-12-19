using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;
using Vault.Api.Infrastructure.Services.Cryptography;

namespace Vault.Api.Infrastructure.Services.Application;

public sealed class InitShareDelivery(IInitSharePackageStore store)
{
    public byte[] Retrieve(Guid recipientId, string? token) =>
        Authorize(recipientId, token).Ciphertext ?? throw MissingPackage();

    public void Acknowledge(Guid recipientId, string? token, string proof)
    {
        var package = Authorize(recipientId, token);
        if (!SharePackageCryptography.Matches(proof, package.AcknowledgementHash)) throw MissingPackage();
        store.Acknowledge(recipientId);
    }

    private InitSharePackage Authorize(Guid recipientId, string? token)
    {
        var package = store.Find(recipientId);
        return package is not null && SharePackageCryptography.Matches(token, package.RetrievalHash) ? package : throw MissingPackage();
    }

    private static AccessException MissingPackage() =>
        new(AccessError.Missing, "Share package does not exist or is unavailable.", "share-package-unavailable");
}
