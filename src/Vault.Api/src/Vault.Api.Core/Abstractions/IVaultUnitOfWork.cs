namespace Vault.Api.Core.Abstractions;

public interface IVaultUnitOfWork
{
    IDisposable BeginRead();
    IDisposable BeginWrite();
    void Commit();
}
