using Microsoft.EntityFrameworkCore;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;

namespace Vault.Api.Data.Sqlite;

public sealed class SqliteKvStore(VaultDbContext db) : IKvStore
{
    public IEnumerable<(string Path, bool Available)> ListLatestPaths(string prefix, bool includeUnavailable)
    {
        var heads = db.Set<KvCurrentVersionRow>().AsQueryable();
        if (prefix.EndsWith('/'))
        {
            // KV prefixes end in '/'. Under SQLite's BINARY collation, '0' immediately follows '/'.
            var end = prefix[..^1] + "0";
            heads = db.Set<KvCurrentVersionRow>().FromSql(
                $"SELECT * FROM KvCurrentVersions WHERE Path >= {prefix} AND Path < {end}");
        }
        else if (prefix.Length != 0) heads = heads.Where(head => head.Path.StartsWith(prefix));

        var latest = from head in heads
                     join version in db.Set<KvVersionRow>() on new { head.Path, head.Version }
                         equals new { version.Path, version.Version }
                     select version;
        if (!includeUnavailable) latest = latest.Where(x => x.DeletedAt == null && x.DestroyedAt == null);
        return latest.Select(x => new { x.Path, Available = x.DeletedAt == null && x.DestroyedAt == null })
            .AsEnumerable().Select(x => (x.Path, x.Available));
    }

    private IQueryable<KvVersionRow> Versions(string path) => db.Set<KvVersionRow>()
        .Where(x => x.Path == path).OrderByDescending(x => x.Version);

    private IQueryable<SecretVersion> Metadata(string path) => Versions(path)
        .Select(x => new SecretVersion(x.Version, x.CreatedAt, x.DeletedAt, x.DestroyedAt));

    public SecretVersion? Latest(string path) => Metadata(path).FirstOrDefault();
    public IReadOnlyList<SecretVersion> History(string path, int? limit = null, long? before = null)
    {
        var versions = Versions(path);
        if (before is { } cursor) versions = versions.Where(x => x.Version < cursor);
        if (limit is { } count) versions = versions.Take(count);
        return versions.Select(x => new SecretVersion(x.Version, x.CreatedAt, x.DeletedAt, x.DestroyedAt)).ToArray();
    }

    public (SecretVersion Metadata, byte[] Ciphertext)? Read(string path, long? version) => FindVersion(path, version) is
        { DeletedAt: null, DestroyedAt: null, Ciphertext: { } ciphertext } row
        ? (new(row.Version, row.CreatedAt, row.DeletedAt, row.DestroyedAt), ciphertext) : null;

    public void Append(string path, long version, byte[] ciphertext, DateTimeOffset createdAt)
    {
        db.Add(new KvVersionRow { Path = path, Version = version, Ciphertext = ciphertext, CreatedAt = createdAt });
        var head = db.Set<KvCurrentVersionRow>().Find(path);
        if (head is null) db.Add(new KvCurrentVersionRow { Path = path, Version = version });
        else head.Version = version;
    }

    public void SoftDelete(string path, long? version, DateTimeOffset now)
    {
        var row = RequireVersion(path, version);
        if (row.DeletedAt is not null || row.DestroyedAt is not null) throw MissingVersion();
        row.DeletedAt = now;
    }

    public void Undelete(string path, long version)
    {
        var row = RequireVersion(path, version);
        if (row.DestroyedAt is not null) throw new AccessException(AccessError.Conflict, "Destroyed versions cannot be restored.", "version-destroyed");
        row.DeletedAt = null;
    }

    public void Destroy(string path, long version, DateTimeOffset now)
    {
        var row = RequireVersion(path, version);
        row.DestroyedAt ??= now;
        row.Ciphertext = null;
    }

    private KvVersionRow? FindVersion(string path, long? version) => version is { } number
        ? db.Set<KvVersionRow>().Find(path, number) : Versions(path).FirstOrDefault();

    private KvVersionRow RequireVersion(string path, long? version) => FindVersion(path, version) ?? throw MissingVersion();
    private static AccessException MissingVersion() => new(AccessError.Missing, "Secret version does not exist or is unavailable.", "version-unavailable");
}

internal sealed class KvVersionRow
{
    public required string Path { get; init; }
    public long Version { get; init; }
    public byte[]? Ciphertext { get; set; }
    public DateTimeOffset? CreatedAt { get; init; }
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset? DestroyedAt { get; set; }
}

internal sealed class KvCurrentVersionRow
{
    public required string Path { get; init; }
    public long Version { get; set; }
}
