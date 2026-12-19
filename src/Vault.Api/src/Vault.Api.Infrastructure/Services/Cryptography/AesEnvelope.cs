using System.Security.Cryptography;

namespace Vault.Api.Infrastructure.Services.Cryptography;

// v1: version | 96-bit nonce | 128-bit tag | ciphertext
internal static class AesEnvelope
{
    public const int KeySize = 32;
    private const byte Version = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    public const int Overhead = 1 + NonceSize + TagSize;

    public static byte[] Encrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        var result = new byte[checked(Overhead + plaintext.Length)];
        result[0] = Version;
        var nonce = result.AsSpan(1, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintext, result.AsSpan(Overhead), result.AsSpan(1 + NonceSize, TagSize), associatedData);
        return result;
    }

    public static byte[] Decrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> envelope, ReadOnlySpan<byte> associatedData)
    {
        if (envelope.Length < Overhead || envelope[0] != Version)
            throw new CryptographicException("Unsupported or incomplete ciphertext envelope.");

        var plaintext = new byte[envelope.Length - Overhead];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(envelope.Slice(1, NonceSize), envelope[Overhead..],
            envelope.Slice(1 + NonceSize, TagSize), plaintext, associatedData);
        return plaintext;
    }
}
