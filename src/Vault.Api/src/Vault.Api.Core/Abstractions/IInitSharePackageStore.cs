using Vault.Api.Core.Entities;

namespace Vault.Api.Core.Abstractions;

public interface IInitSharePackageStore
{
    InitSharePackage? Find(Guid recipientId);
    void Acknowledge(Guid recipientId);
}
