using System.Security.Cryptography;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;
using Xunit;
using Vault.Api.Infrastructure.Services.Cryptography;

namespace Vault.Api.Tests;

public sealed class VaultBarrierTests
{
    [Fact]
    public void InitializationRequiresBootstrapTokenAndIsOneTime()
    {
        var store = new SealStore();
        using var barrier = new VaultBarrier(store);
        Assert.Equal(new SealStatus(false, true, 0, 0, 0), barrier.GetStatus());
        var token = Assert.IsType<string>(barrier.GetBootstrapToken());
        Assert.Equal(VaultError.InvalidBootstrapToken,
            Assert.Throws<VaultException>(() => barrier.Initialize(5, 3, "invalid")).Error);
        Assert.Equal(VaultError.InvalidSealParameters,
            Assert.Throws<VaultException>(() => barrier.Initialize(2, 3, token)).Error);
        Assert.Null(store.Load());
        Assert.Equal(5, barrier.Initialize(5, 3, token).Count);
        Assert.Null(barrier.GetBootstrapToken());
        Assert.Equal(new SealStatus(true, true, 5, 3, 0), barrier.GetStatus());
        Assert.Equal(VaultError.AlreadyInitialized,
            Assert.Throws<VaultException>(() => barrier.Initialize(5, 3, token)).Error);
    }

    [Fact]
    public void AllThreeOfFiveCombinationsWorkAfterRestart()
    {
        var store = new SealStore();
        using var initial = new VaultBarrier(store);
        var shares = initial.Initialize(5, 3, initial.GetBootstrapToken()!);
        for (var a = 0; a < shares.Count; a++)
        for (var b = a + 1; b < shares.Count; b++)
        for (var c = b + 1; c < shares.Count; c++)
        {
            using var restarted = new VaultBarrier(store);
            Assert.Null(restarted.GetBootstrapToken());
            Assert.Equal(new SealStatus(true, true, 5, 3, 0), restarted.GetStatus());
            Assert.Equal(1, restarted.Unseal(shares[c]).Progress);
            Assert.Equal(1, restarted.Unseal(shares[c]).Progress);
            Assert.Equal(new SealStatus(true, true, 5, 3, 2), restarted.Unseal(shares[a]));
            Assert.Equal(new SealStatus(true, false, 5, 3, 0), restarted.Unseal(shares[b]));
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(255, 1)]
    [InlineData(255, 255)]
    public void ShamirWorksAtBoundaryValues(int count, int threshold)
    {
        using var barrier = new VaultBarrier(new SealStore());
        var shares = barrier.Initialize(count, threshold, barrier.GetBootstrapToken()!);
        foreach (var share in shares.Reverse().Take(threshold - 1))
            Assert.True(barrier.Unseal(share).Sealed);
        Assert.False(barrier.Unseal(shares[count - threshold]).Sealed);
    }

    [Fact]
    public void InvalidShareSetResetsUnsealProgress()
    {
        using var barrier = new VaultBarrier(new SealStore());
        var shares = barrier.Initialize(3, 2, barrier.GetBootstrapToken()!);
        var invalidShare = Convert.FromBase64String(shares[1]);
        invalidShare[^1] ^= 1;
        barrier.Unseal(shares[0]);
        Assert.Equal(VaultError.InvalidShareSet,
            Assert.Throws<VaultException>(() => barrier.Unseal(Convert.ToBase64String(invalidShare))).Error);
        Assert.Equal(new SealStatus(true, true, 3, 2, 0), barrier.GetStatus());
        barrier.Unseal(shares[0]);
        Assert.False(barrier.Unseal(shares[2]).Sealed);
    }

    [Fact]
    public void DataCiphertextAuthenticatesContentAndContextAcrossSealAndRestart()
    {
        var store = new SealStore();
        using var barrier = new VaultBarrier(store);
        var share = barrier.Initialize(1, 1, barrier.GetBootstrapToken()!)[0];
        Assert.Equal(VaultError.Sealed,
            Assert.Throws<VaultException>(() => barrier.Encrypt("secret"u8, "record:1"u8)).Error);
        barrier.Unseal(share);
        var ciphertext = barrier.Encrypt("secret"u8, "record:1"u8);
        Assert.False(ciphertext.SequenceEqual(barrier.Encrypt("secret"u8, "record:1"u8)));
        Assert.True(barrier.Seal().Sealed);
        Assert.Equal(VaultError.Sealed,
            Assert.Throws<VaultException>(() => barrier.Decrypt(ciphertext, "record:1"u8)).Error);

        using var restarted = new VaultBarrier(store);
        restarted.Unseal(share);
        Assert.Equal("secret"u8.ToArray(), restarted.Decrypt(ciphertext, "record:1"u8));
        Assert.Throws<AuthenticationTagMismatchException>(() => restarted.Decrypt(ciphertext, "record:2"u8));
        ciphertext[^1] ^= 1;
        Assert.Throws<AuthenticationTagMismatchException>(() => restarted.Decrypt(ciphertext, "record:1"u8));
    }

    [Fact]
    public void RestartBeforeInitReplacesBootstrapToken()
    {
        var store = new SealStore();
        using var initial = new VaultBarrier(store);
        using var restarted = new VaultBarrier(store);
        var oldToken = initial.GetBootstrapToken()!;
        var newToken = restarted.GetBootstrapToken()!;
        Assert.False(oldToken == newToken, "Bootstrap credential was reused.");
        Assert.Equal(VaultError.InvalidBootstrapToken,
            Assert.Throws<VaultException>(() => restarted.Initialize(3, 2, oldToken)).Error);
        Assert.Equal(3, restarted.Initialize(3, 2, newToken).Count);
    }

    [Fact]
    public void SealClearsIncompleteQuorumAndKeepsVaultInitialized()
    {
        using var barrier = new VaultBarrier(new SealStore());
        Assert.Equal(VaultError.NotInitialized, Assert.Throws<VaultException>(() => barrier.Unseal("bad")).Error);
        var shares = barrier.Initialize(4, 2, barrier.GetBootstrapToken()!);
        Assert.Equal(1, barrier.Unseal(shares[0]).Progress);
        Assert.Equal(new SealStatus(true, true, 4, 2, 0), barrier.Seal());
        Assert.Equal(new SealStatus(true, true, 4, 2, 1), barrier.Unseal(shares[1]));
        Assert.False(barrier.Unseal(shares[2]).Sealed);
    }

    [Theory]
    [InlineData("length")]
    [InlineData("base64")]
    [InlineData("zero-coordinate")]
    [InlineData("out-of-range-coordinate")]
    public void MalformedShareDoesNotAdvanceOrClearPendingProgress(string kind)
    {
        using var barrier = new VaultBarrier(new SealStore());
        var shares = barrier.Initialize(4, 2, barrier.GetBootstrapToken()!);
        var bytes = Convert.FromBase64String(shares[1]);
        bytes[0] = kind == "zero-coordinate" ? (byte)0 : (byte)5;
        var invalid = kind switch
        {
            "length" => shares[1][..^1],
            "base64" => "!" + shares[1][1..],
            _ => Convert.ToBase64String(bytes)
        };
        barrier.Unseal(shares[0]);
        Assert.Equal(VaultError.InvalidShare, Assert.Throws<VaultException>(() => barrier.Unseal(invalid)).Error);
        Assert.Equal(1, barrier.GetStatus().Progress);
        Assert.False(barrier.Unseal(shares[1]).Sealed);
    }

    [Fact]
    public void RecoveryRejectsForeignQuorumWithoutChangingTheDataKey()
    {
        using var barrier = new VaultBarrier(new SealStore());
        using var another = new VaultBarrier(new SealStore());
        var local = barrier.Initialize(3, 2, barrier.GetBootstrapToken()!);
        var foreign = another.Initialize(3, 2, another.GetBootstrapToken()!);
        barrier.Unseal(local[0]);
        Assert.Equal(VaultError.Sealed, Assert.Throws<VaultException>(() => barrier.VerifyRecoveryQuorum(local.Take(2).ToArray())).Error);
        Assert.Equal(1, barrier.GetStatus().Progress);
        barrier.Unseal(local[1]);
        var ciphertext = barrier.Encrypt("before"u8, "record"u8);
        Assert.Equal(VaultError.InvalidShareSet,
            Assert.Throws<VaultException>(() => barrier.VerifyRecoveryQuorum(foreign.Take(2).ToArray())).Error);
        barrier.VerifyRecoveryQuorum([local[2], local[0]]);
        Assert.Equal(new SealStatus(true, false, 3, 2, 0), barrier.GetStatus());
        Assert.Equal("before"u8.ToArray(), barrier.Decrypt(ciphertext, "record"u8));
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("unknown-version")]
    [InlineData("nonce")]
    [InlineData("tag")]
    public void EnvelopeRejectsMalformedHeadersAndAuthenticationFields(string field)
    {
        using var barrier = new VaultBarrier(new SealStore());
        var shares = barrier.Initialize(1, 1, barrier.GetBootstrapToken()!);
        Assert.True(shares.Count == 1, "Expected a single share.");
        var share = shares[0];
        barrier.Unseal(share);
        var empty = barrier.Encrypt([], "empty"u8);
        Assert.Empty(barrier.Decrypt(empty, "empty"u8));
        var invalid = empty.ToArray();
        switch (field)
        {
            case "truncated": invalid = invalid[..^1]; break;
            case "unknown-version": invalid[0] = 0xff; break;
            case "nonce": invalid[1] ^= 1; break;
            case "tag": invalid[^1] ^= 1; break;
        }
        Assert.ThrowsAny<CryptographicException>(() => barrier.Decrypt(invalid, "empty"u8));
    }

    private sealed class SealStore : IVaultSealStore
    {
        private VaultSeal? _seal;
        public VaultSeal? Load() => _seal;
        public void Create(VaultSeal seal, IReadOnlyList<InitSharePackage>? packages = null) => _seal = seal;
    }
}
