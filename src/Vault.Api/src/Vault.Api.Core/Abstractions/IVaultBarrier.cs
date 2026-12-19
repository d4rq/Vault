using Vault.Api.Core.Entities;

namespace Vault.Api.Core.Abstractions;

public interface IVaultBarrier
{
    SealStatus GetStatus();
    IReadOnlyList<string> Initialize(int shares, int threshold, string bootstrapToken);
    SealStatus Unseal(string share);
    SealStatus Seal();
    void VerifyRecoveryQuorum(IReadOnlyList<string> shares);
    byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData);
    byte[] Decrypt(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> associatedData);
}
