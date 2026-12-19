using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;
using Vault.Api.Infrastructure.Services;

namespace Vault.Api.Infrastructure.Services.Kv;

public sealed class KvSecretEngine(IKvStore store, IVaultBarrier barrier, TimeProvider clock) : IVersionedSecretEngine, IBrowsableSecretEngine
{
    public string Mount => "kv";

    public string[] List(string path) => ListChildren(path, includeUnavailable: false, (_, _) => true);

    public string[] ListVisible(string path, Func<string, bool, bool> isVisible) =>
        ListChildren(path, includeUnavailable: true, isVisible);

    private string[] ListChildren(string path, bool includeUnavailable, Func<string, bool, bool> isVisible)
    {
        var prefix = path.Length == 0 ? "" : path + "/";
        return store.ListLatestPaths(prefix, includeUnavailable).Where(entry => isVisible(entry.Path, entry.Available)).Select(entry =>
        {
            var relative = entry.Path[prefix.Length..];
            var separator = relative.IndexOf('/');
            return separator < 0 ? relative : relative[..(separator + 1)];
        }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    public JsonElement Read(string path) => ReadVersion(path, null).Data;
    public void Create(string path, JsonElement data) => CreateVersion(path, data, null);
    public void Update(string path, JsonElement data) => UpdateVersion(path, data, null);
    public void Delete(string path) => DeleteVersion(path, null);

    public SecretVersionData ReadVersion(string path, long? version)
    {
        ValidateVersion(version);
        var (metadata, ciphertext) = store.Read(path, version) ?? throw MissingVersion();
        var plaintext = barrier.Decrypt(ciphertext, Context(path, metadata.Version));
        try
        {
            using var document = JsonDocument.Parse(plaintext);
            return new(document.RootElement.Clone(), metadata);
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    public long CreateVersion(string path, JsonElement data, long? cas) => Write(path, data, cas, create: true);
    public long UpdateVersion(string path, JsonElement data, long? cas) => Write(path, data, cas, create: false);

    public IReadOnlyList<SecretVersion> History(string path, int? limit = null, long? before = null)
    {
        var history = store.History(path, limit, before);
        return history.Count > 0 || (before.HasValue && store.Latest(path) is not null) ? history : throw MissingVersion();
    }

    public void DeleteVersion(string path, long? version)
    {
        ValidateVersion(version);
        store.SoftDelete(path, version, clock.GetUtcNow());
    }

    public void UndeleteVersion(string path, long version)
    {
        ValidateVersion(version);
        store.Undelete(path, version);
    }

    public void DestroyVersion(string path, long version)
    {
        ValidateVersion(version);
        store.Destroy(path, version, clock.GetUtcNow());
    }

    private long Write(string path, JsonElement data, long? cas, bool create)
    {
        if (cas is < 0) throw new AccessException(AccessError.Invalid, "CAS must be non-negative.");
        var latest = store.Latest(path);
        var current = latest?.Version ?? 0;
        if (cas is { } expected && expected != current)
            throw new AccessException(AccessError.Conflict, "CAS does not match the latest version.", "cas-mismatch");
        if (create && latest?.Available == true)
            throw new AccessException(AccessError.Conflict, "Secret already exists.", "secret-exists");
        if (!create && latest?.Available != true) throw MissingVersion();
        if (current == long.MaxValue) throw new AccessException(AccessError.Conflict, "Version counter exhausted.", "version-exhausted");
        if (data.ValueKind != JsonValueKind.Object)
            throw new AccessException(AccessError.Invalid, "Secret data must be a JSON object.");

        var next = current + 1;
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(data);
        try
        {
            store.Append(path, next, barrier.Encrypt(plaintext, Context(path, next)), clock.GetUtcNow());
            return next;
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    private static void ValidateVersion(long? version)
    {
        if (version is <= 0) throw new AccessException(AccessError.Invalid, "Version must be positive.");
    }

    private static AccessException MissingVersion() => new(AccessError.Missing, "Secret version does not exist or is unavailable.", "version-unavailable");

    // v1 keeps compatibility with ciphertext written before the version migration.
    private byte[] Context(string path, long version) => Encoding.UTF8.GetBytes(version == 1
        ? $"vault:engine:v1:{Mount}/{path}"
        : string.Create(CultureInfo.InvariantCulture, $"vault:engine:v2:{Mount}/{path}:{version}"));
}
