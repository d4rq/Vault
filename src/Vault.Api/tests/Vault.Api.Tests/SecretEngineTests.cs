using System.Text.Json;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;
using Xunit;
using Vault.Api.Infrastructure.Services.Application;
using Vault.Api.Infrastructure.Services.Kv;

namespace Vault.Api.Tests;

public sealed class SecretEngineTests
{
    [Fact]
    public void RegistryResolvesExactMountAndRejectsUnknownMount()
    {
        var kv = new Engine("kv");
        var other = new Engine("custom");
        var registry = new SecretEngines([kv, other]);
        Assert.Same(kv, registry.Get("kv"));
        Assert.Same(other, registry.Get("custom"));
        Assert.Equal(AccessError.Missing, Assert.Throws<AccessException>(() => registry.Get("KV")).Error);
    }

    [Fact]
    public void RegistryRejectsDuplicateReservedAndMalformedMounts()
    {
        Assert.Throws<ArgumentException>(() => new SecretEngines([new Engine("kv"), new Engine("kv")]));
        Assert.Throws<InvalidOperationException>(() => new SecretEngines([new Engine("sys")]));
        Assert.Equal(AccessError.Invalid,
            Assert.Throws<AccessException>(() => new SecretEngines([new Engine("bad/mount")])).Error);
    }

    [Fact]
    public void ListReturnsOrdinalSortedDistinctImmediateChildren()
    {
        var store = new KvStore
        {
            Paths = ["team/shared/b", "team/shared/a", "team/z", "team/a", "team/shared", "team-other/a"]
        };
        var kv = new KvSecretEngine(store, null!, TimeProvider.System);
        Assert.Equal(["a", "shared", "shared/", "z"], kv.List("team"));
        Assert.Equal(["team-other/", "team/"], kv.List(""));
        Assert.Empty(kv.List("unknown"));
    }

    [Fact]
    public void VersionAndCasValidationFailBeforeEncryptionOrPersistence()
    {
        var store = new KvStore { Current = new SecretVersion(4, null, null, null) };
        var kv = new KvSecretEngine(store, null!, TimeProvider.System);
        var data = JsonSerializer.SerializeToElement(new { value = "test" });
        AssertError(AccessError.Invalid, () => kv.CreateVersion("item", data, -1));
        AssertError(AccessError.Conflict, () => kv.UpdateVersion("item", data, 3));
        AssertError(AccessError.Conflict, () => kv.CreateVersion("item", data, 4));
        AssertError(AccessError.Invalid, () => kv.UpdateVersion("item", JsonSerializer.SerializeToElement(7), 4));
        AssertError(AccessError.Invalid, () => kv.ReadVersion("item", 0));
        AssertError(AccessError.Invalid, () => kv.DeleteVersion("item", -1));
        AssertError(AccessError.Invalid, () => kv.UndeleteVersion("item", 0));
        AssertError(AccessError.Invalid, () => kv.DestroyVersion("item", 0));
        store.Current = new SecretVersion(4, null, DateTimeOffset.UnixEpoch, null);
        AssertError(AccessError.Missing, () => kv.UpdateVersion("item", data, 4));
        store.Current = new SecretVersion(long.MaxValue, null, null, null);
        AssertError(AccessError.Conflict, () => kv.UpdateVersion("item", data, long.MaxValue));
    }

    private static void AssertError(AccessError expected, Action action) =>
        Assert.Equal(expected, Assert.Throws<AccessException>(action).Error);

    private sealed class Engine(string mount) : ISecretEngine
    {
        public string Mount => mount;
        public string[] List(string path) => throw new NotSupportedException();
        public JsonElement Read(string path) => throw new NotSupportedException();
        public void Create(string path, JsonElement data) => throw new NotSupportedException();
        public void Update(string path, JsonElement data) => throw new NotSupportedException();
        public void Delete(string path) => throw new NotSupportedException();
    }

    private sealed class KvStore : IKvStore
    {
        public string[] Paths { get; init; } = [];
        public SecretVersion? Current { get; set; }
        public IEnumerable<(string Path, bool Available)> ListLatestPaths(string prefix, bool includeUnavailable) =>
            Paths.Where(path => path.StartsWith(prefix, StringComparison.Ordinal)).Select(path => (path, true));
        public SecretVersion? Latest(string path) => Current;
        public IReadOnlyList<SecretVersion> History(string path, int? limit = null, long? before = null) => throw new NotSupportedException();
        public (SecretVersion Metadata, byte[] Ciphertext)? Read(string path, long? version) => throw new NotSupportedException();
        public void Append(string path, long version, byte[] ciphertext, DateTimeOffset createdAt) => throw new NotSupportedException();
        public void SoftDelete(string path, long? version, DateTimeOffset now) => throw new NotSupportedException();
        public void Undelete(string path, long version) => throw new NotSupportedException();
        public void Destroy(string path, long version, DateTimeOffset now) => throw new NotSupportedException();
    }
}
