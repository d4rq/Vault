using System.Text.Json;
using Vault.Api.Core.Entities;

namespace Vault.Api.Core.Abstractions;

public interface ISecretEngine
{
    string Mount { get; }
    string[] List(string path);
    JsonElement Read(string path);
    void Create(string path, JsonElement data);
    void Update(string path, JsonElement data);
    void Delete(string path);
}

public interface IBrowsableSecretEngine : ISecretEngine
{
    // Apply visibility to full keys and latest-version availability before collapsing into children.
    string[] ListVisible(string path, Func<string, bool, bool> isVisible);
}

public interface IVersionedSecretEngine : ISecretEngine
{
    SecretVersionData ReadVersion(string path, long? version);
    long CreateVersion(string path, JsonElement data, long? cas);
    long UpdateVersion(string path, JsonElement data, long? cas);
    IReadOnlyList<SecretVersion> History(string path, int? limit = null, long? before = null);
    void DeleteVersion(string path, long? version);
    void UndeleteVersion(string path, long version);
    void DestroyVersion(string path, long version);
}
