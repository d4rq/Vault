using System.Security.Cryptography;
using System.Text;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;

namespace Vault.Api.Infrastructure.Services.Application;

public sealed class UserpassService(IAccessStore users, ISessionStore sessions, VaultMutations mutations, TimeProvider clock)
{
    // Format v1: version byte, 16-byte salt, 32-byte PBKDF2-SHA256 digest.
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const int RecordSize = 1 + SaltSize + HashSize;
    private static readonly byte[] Dummy = RandomNumberGenerator.GetBytes(RecordSize);

    public void SetPassword(VaultOperation operation, string name, string password)
    {
        VaultPaths.Name(name);
        if (string.IsNullOrWhiteSpace(password) || password.EnumerateRunes().Count() is < 15 or > 256)
            throw new AccessException(AccessError.Invalid, "Password must contain 15 to 256 characters.");
        var record = new byte[RecordSize];
        record[0] = 1;
        RandomNumberGenerator.Fill(record.AsSpan(1, SaltSize));
        Derive(password, record, record.AsSpan(1 + SaltSize));
        Change(operation, name, record);
    }

    public void DeletePassword(VaultOperation operation, string name) =>
        Change(operation, VaultPaths.Name(name), null);

    private void Change(VaultOperation operation, string name, byte[]? record) =>
        mutations.ChangePassword(operation, () =>
        {
            users.SetPasswordHash(name, record);
            sessions.RevokeSessions(new Subject("user", name), clock.GetUtcNow(), SessionMethod.Userpass);
        });

    public (string Token, DateTimeOffset ExpiresAt) Login(VaultOperation operation, string username, string password)
    {
        var stored = users.GetPasswordHash(VaultPaths.Name(username));
        var valid = stored is { Length: RecordSize } && stored[0] == 1;
        var record = valid ? stored! : Dummy;
        Span<byte> digest = stackalloc byte[HashSize];
        Derive(password, record, digest);
        var matches = CryptographicOperations.FixedTimeEquals(digest, record.AsSpan(1 + SaltSize));
        CryptographicOperations.ZeroMemory(digest);
        if (!matches || !valid) throw InvalidCredentials();

        var issued = mutations.Login(operation, () =>
        {
            // Derivation runs outside the write lock. Reject a concurrent reset, deletion or disable.
            var current = users.GetPasswordHash(username);
            if (current is null || !CryptographicOperations.FixedTimeEquals(record, current))
                throw InvalidCredentials();
            return new VerifiedLogin(new Subject("user", username), SessionMethod.Userpass, TimeSpan.FromMinutes(15));
        });
        return (issued.Token, issued.ExpiresAt);
    }

    private static void Derive(string password, byte[] record, Span<byte> digest) =>
        Rfc2898DeriveBytes.Pbkdf2(password, record.AsSpan(1, SaltSize), digest, 600_000, HashAlgorithmName.SHA256);

    private static AccessException InvalidCredentials() =>
        new(AccessError.Unauthorized, "Invalid username or password.", "invalid-userpass-credentials");
}
