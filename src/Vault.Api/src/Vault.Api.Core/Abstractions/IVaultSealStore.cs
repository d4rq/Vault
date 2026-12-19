using Vault.Api.Core.Entities;

namespace Vault.Api.Core.Abstractions;

public interface IVaultSealStore
{
    VaultSeal? Load();
    void Create(VaultSeal seal, IReadOnlyList<InitSharePackage>? packages = null);
}
