using System.Security.Cryptography;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;

namespace Vault.Api.Infrastructure.Services.Cryptography;

public sealed class VaultBarrier : IVaultBarrier, IDisposable
{
    private readonly IVaultSealStore _store;
    private readonly object _gate = new();
    private readonly Dictionary<byte, byte[]> _pendingShares = new();
    private VaultSeal? _seal;
    private byte[]? _bootstrapToken;
    private byte[]? _dataKey;

    public VaultBarrier(IVaultSealStore store)
    {
        _store = store;
        _seal = store.Load();
        if (_seal is null)
            _bootstrapToken = RandomNumberGenerator.GetBytes(AesEnvelope.KeySize);
        else if (!ValidParameters(_seal.Shares, _seal.Threshold) ||
                 _seal.WrappedDataKey.Length != AesEnvelope.KeySize + AesEnvelope.Overhead)
            throw new InvalidOperationException("Invalid persisted vault seal.");
    }

    // Only the composition root uses this, before serving requests.
    public string? GetBootstrapToken()
    {
        lock (_gate)
            return _bootstrapToken is null ? null : Convert.ToBase64String(_bootstrapToken);
    }

    public SealStatus GetStatus()
    {
        lock (_gate)
            return CurrentStatus();
    }

    public IReadOnlyList<string> Initialize(int shares, int threshold, string bootstrapToken) =>
        Initialize(shares, threshold, bootstrapToken, recipients: null);

    public void InitializeForDelivery(IReadOnlyList<InitShareRecipient> recipients, int threshold, string bootstrapToken) =>
        Initialize(recipients.Count, threshold, bootstrapToken, recipients);

    private IReadOnlyList<string> Initialize(int shares, int threshold, string bootstrapToken,
        IReadOnlyList<InitShareRecipient>? recipients)
    {
        lock (_gate)
        {
            if (_seal is not null)
                throw new VaultException(VaultError.AlreadyInitialized, "Vault is already initialized.");
            if (!MatchesBootstrapToken(bootstrapToken))
                throw new VaultException(VaultError.InvalidBootstrapToken, "Invalid bootstrap token.");
            if (!ValidParameters(shares, threshold))
                throw new VaultException(VaultError.InvalidSealParameters, "Expected 1 <= threshold <= shares <= 255.");

            Span<byte> kek = stackalloc byte[AesEnvelope.KeySize];
            Span<byte> dek = stackalloc byte[AesEnvelope.KeySize];
            try
            {
                RandomNumberGenerator.Fill(kek);
                RandomNumberGenerator.Fill(dek);
                var wrappedKey = AesEnvelope.Encrypt(kek, dek, SealContext(shares, threshold));
                var rawShares = ShamirSecretSharing.Split(kek, shares, threshold);
                try
                {
                    var packages = recipients is null ? null : SharePackageCryptography.EncryptShares(recipients, rawShares);
                    var response = recipients is null ? rawShares.Select(Convert.ToBase64String).ToArray() : [];
                    var seal = new VaultSeal(shares, threshold, wrappedKey);
                    _store.Create(seal, packages);
                    _seal = seal;
                    Clear(ref _bootstrapToken);
                    return response;
                }
                finally
                {
                    foreach (var share in rawShares)
                        CryptographicOperations.ZeroMemory(share);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(kek);
                CryptographicOperations.ZeroMemory(dek);
            }
        }
    }

    public SealStatus Unseal(string share)
    {
        lock (_gate)
        {
            var seal = _seal ?? throw new VaultException(VaultError.NotInitialized, "Vault is not initialized.");
            if (_dataKey is not null)
                return CurrentStatus();

            var decoded = DecodeShare(share, seal.Shares);
            if (!_pendingShares.TryAdd(decoded[0], decoded))
                CryptographicOperations.ZeroMemory(decoded);

            if (_pendingShares.Count == seal.Threshold)
                CompleteUnseal(seal);
            return CurrentStatus();
        }
    }

    public SealStatus Seal()
    {
        lock (_gate)
        {
            Clear(ref _dataKey);
            ClearShares();
            return CurrentStatus();
        }
    }

    public void VerifyRecoveryQuorum(IReadOnlyList<string> shares)
    {
        lock (_gate)
        {
            var seal = _seal ?? throw new VaultException(VaultError.NotInitialized, "Vault is not initialized.");
            var dataKey = RequireDataKey();
            if (shares.Count != seal.Threshold)
                throw new VaultException(VaultError.InvalidShareSet, "Supply exactly the configured number of distinct shares.");

            var recoveryShares = new Dictionary<byte, byte[]>();
            byte[]? candidate = null;
            try
            {
                foreach (var share in shares)
                {
                    var decoded = DecodeShare(share, seal.Shares);
                    if (recoveryShares.TryAdd(decoded[0], decoded)) continue;
                    CryptographicOperations.ZeroMemory(decoded);
                    throw new VaultException(VaultError.InvalidShareSet, "Recovery shares must be distinct.");
                }
                candidate = UnwrapKey(seal, recoveryShares.Values);
                if (!CryptographicOperations.FixedTimeEquals(candidate, dataKey))
                    throw new VaultException(VaultError.InvalidShareSet, "Invalid recovery quorum.");
            }
            catch (AuthenticationTagMismatchException)
            {
                throw new VaultException(VaultError.InvalidShareSet, "Invalid recovery quorum.");
            }
            finally
            {
                Clear(ref candidate);
                foreach (var share in recoveryShares.Values) CryptographicOperations.ZeroMemory(share);
            }
        }
    }

    public byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        lock (_gate)
            return AesEnvelope.Encrypt(RequireDataKey(), plaintext, associatedData);
    }

    public byte[] Decrypt(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> associatedData)
    {
        lock (_gate)
            return AesEnvelope.Decrypt(RequireDataKey(), ciphertext, associatedData);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            Clear(ref _bootstrapToken);
            Clear(ref _dataKey);
            ClearShares();
        }
    }

    private void CompleteUnseal(VaultSeal seal)
    {
        try { _dataKey = UnwrapKey(seal, _pendingShares.Values); }
        catch (AuthenticationTagMismatchException)
        {
            throw new VaultException(VaultError.InvalidShareSet, "Shares did not unlock the vault. Unseal progress was reset.");
        }
        finally { ClearShares(); }
    }

    private static byte[] UnwrapKey(VaultSeal seal, IReadOnlyCollection<byte[]> shares)
    {
        var kek = ShamirSecretSharing.Combine(shares, AesEnvelope.KeySize);
        try { return AesEnvelope.Decrypt(kek, seal.WrappedDataKey, SealContext(seal.Shares, seal.Threshold)); }
        finally { CryptographicOperations.ZeroMemory(kek); }
    }

    private static byte[] DecodeShare(string? share, int shares)
    {
        Span<byte> decoded = stackalloc byte[AesEnvelope.KeySize + 1];
        try
        {
            if (share?.Length != 44 || !Convert.TryFromBase64String(share, decoded, out var length) ||
                length != decoded.Length || decoded[0] == 0 || decoded[0] > shares)
                throw new VaultException(VaultError.InvalidShare, "Invalid Shamir share.");
            return decoded.ToArray();
        }
        finally { CryptographicOperations.ZeroMemory(decoded); }
    }

    private bool MatchesBootstrapToken(string token)
    {
        Span<byte> decoded = stackalloc byte[AesEnvelope.KeySize];
        try
        {
            return _bootstrapToken is not null && token.Length == 44 &&
                   Convert.TryFromBase64String(token, decoded, out var length) && length == decoded.Length &&
                   CryptographicOperations.FixedTimeEquals(_bootstrapToken, decoded);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decoded);
        }
    }

    private static bool ValidParameters(int shares, int threshold) => threshold >= 1 && threshold <= shares && shares <= 255;

    private static byte[] SealContext(int shares, int threshold) => [.. "vault:wrap-dek:v1"u8, (byte)shares, (byte)threshold];

    private SealStatus CurrentStatus() =>
        new(_seal is not null, _dataKey is null, _seal?.Shares ?? 0, _seal?.Threshold ?? 0, _pendingShares.Count);

    private byte[] RequireDataKey() => _dataKey ?? throw new VaultException(VaultError.Sealed, "Vault is sealed.");

    private void ClearShares()
    {
        foreach (var share in _pendingShares.Values)
            CryptographicOperations.ZeroMemory(share);
        _pendingShares.Clear();
    }

    private static void Clear(ref byte[]? secret)
    {
        if (secret is not null)
            CryptographicOperations.ZeroMemory(secret);
        secret = null;
    }
}
