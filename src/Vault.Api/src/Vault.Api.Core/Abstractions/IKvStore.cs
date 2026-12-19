using Vault.Api.Core.Entities;

namespace Vault.Api.Core.Abstractions;

public interface IKvStore
{
    IEnumerable<(string Path, bool Available)> ListLatestPaths(string prefix, bool includeUnavailable);
    SecretVersion? Latest(string path);
    IReadOnlyList<SecretVersion> History(string path, int? limit = null, long? before = null);
    (SecretVersion Metadata, byte[] Ciphertext)? Read(string path, long? version);
    void Append(string path, long version, byte[] ciphertext, DateTimeOffset createdAt);
    void SoftDelete(string path, long? version, DateTimeOffset now);
    void Undelete(string path, long version);
    void Destroy(string path, long version, DateTimeOffset now);
}
