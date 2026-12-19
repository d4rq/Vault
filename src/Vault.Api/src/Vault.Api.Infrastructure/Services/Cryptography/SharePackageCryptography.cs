using System.Security.Cryptography;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;

namespace Vault.Api.Infrastructure.Services.Cryptography;

internal static class SharePackageCryptography
{
    internal static bool Matches(string? candidate, byte[] expected) => candidate is not null &&
        IsCredential(candidate) && CryptographicOperations.FixedTimeEquals(Hash(candidate), expected);

    private static byte[] Hash(string credential)
    {
        Span<byte> decoded = stackalloc byte[32];
        try
        {
            Convert.FromHexString(credential, decoded, out _, out _);
            return SHA256.HashData(decoded);
        }
        finally { CryptographicOperations.ZeroMemory(decoded); }
    }

    internal static InitSharePackage[] EncryptShares(IReadOnlyList<InitShareRecipient> recipients, byte[][] shares)
    {
        var ids = new HashSet<Guid>();
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var packages = new InitSharePackage[recipients.Count];
        for (var i = 0; i < packages.Length; i++)
        {
            var recipient = recipients[i];
            if (recipient.Id == Guid.Empty || !ids.Add(recipient.Id) ||
                !IsCredential(recipient.RetrievalToken) || !tokens.Add(recipient.RetrievalToken))
                throw new AccessException(AccessError.Invalid, "Supply a distinct recipient ID and retrieval token for each share.");

            using var rsa = RSA.Create();
            try
            {
                var spki = Convert.FromBase64String(recipient.PublicKey);
                rsa.ImportSubjectPublicKeyInfo(spki, out var consumed);
                if (consumed != spki.Length || rsa.KeySize is < 2048 or > 4096 ||
                    !keys.Add(Convert.ToHexString(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()))))
                    throw InvalidKey();
                packages[i] = EncryptShare(recipient, shares[i], rsa);
            }
            catch (Exception exception) when (exception is FormatException or CryptographicException)
            {
                throw InvalidKey();
            }
        }
        return packages;
    }

    private static InitSharePackage EncryptShare(InitShareRecipient recipient, byte[] share, RSA rsa)
    {
        var plaintext = new byte[share.Length + 32];
        try
        {
            share.CopyTo(plaintext, 0);
            var proof = plaintext.AsSpan(share.Length);
            RandomNumberGenerator.Fill(proof);
            return new(recipient.Id, Hash(recipient.RetrievalToken), SHA256.HashData(proof),
                rsa.Encrypt(plaintext, RSAEncryptionPadding.OaepSHA256));
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    private static AccessException InvalidKey() =>
        new(AccessError.Invalid, "Supply a distinct base64 DER RSA SubjectPublicKeyInfo key (2048–4096 bits) per recipient.");

    private static bool IsCredential(ReadOnlySpan<char> value) =>
        value.Length == 64 && !value.ContainsAnyExcept("0123456789abcdef");
}
