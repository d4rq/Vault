using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;

namespace Vault.Api.Data.Sqlite;

public sealed class SqliteAppRoleStore(VaultDbContext db) : IAppRoleStore
{
    public string[] ListRoles() => db.Set<AppRoleRow>().OrderBy(x => x.Name).Select(x => x.Name).ToArray();

    public ActiveSecretId[] ListActiveSecretIds(string name, DateTimeOffset now) =>
        db.Set<SecretIdRow>().Where(x => x.RoleName == name && x.RevokedAtTicks == null &&
            x.RemainingUses > 0 && x.ExpiresAtTicks > now.UtcTicks)
            .OrderBy(x => x.ExpiresAtTicks).ThenBy(x => x.Accessor)
            .Select(x => new ActiveSecretId(x.Accessor, new DateTimeOffset(x.ExpiresAtTicks, TimeSpan.Zero), x.RemainingUses))
            .ToArray();

    public void AddRole(string name, string roleId, int tokenTtlSeconds) =>
        db.Add(new AppRoleRow { Name = name, RoleId = roleId, TokenTtlSeconds = tokenTtlSeconds });

    public (string RoleId, bool Enabled, int TokenTtlSeconds) GetRole(string name)
    {
        var row = FindRole(name);
        return (row.RoleId, row.Enabled, row.TokenTtlSeconds);
    }

    public void SetEnabled(string name, bool enabled) => FindRole(name).Enabled = enabled;

    public void AddSecretId(string name, Guid accessor, string hash, DateTimeOffset expiresAt, int uses)
    {
        _ = FindRole(name);
        db.Add(new SecretIdRow
        {
            RoleName = name, Accessor = accessor, Hash = hash, ExpiresAtTicks = expiresAt.UtcTicks, RemainingUses = uses
        });
    }

    public void RevokeSecretId(string name, Guid accessor, DateTimeOffset now)
    {
        var row = db.Set<SecretIdRow>().Find(accessor);
        if (row is null || row.RoleName != name)
            throw new AccessException(AccessError.Missing, "SecretID does not exist.", "secret-id-not-found");
        row.RevokedAtTicks ??= now.UtcTicks;
    }

    public (Subject Subject, int TokenTtlSeconds)? ConsumeSecretId(string roleId, string hash, DateTimeOffset now)
    {
        var match = (from role in db.Set<AppRoleRow>()
                     join secret in db.Set<SecretIdRow>() on role.Name equals secret.RoleName
                     join subject in db.Set<SubjectRow>() on new { Type = role.SubjectType, role.Name } equals
                         new { subject.Type, subject.Name }
                     where role.RoleId == roleId && role.Enabled && subject.Enabled && secret.Hash == hash &&
                         secret.RevokedAtTicks == null && secret.ExpiresAtTicks > now.UtcTicks && secret.RemainingUses > 0
                     select new { Role = role, Secret = secret }).SingleOrDefault();
        if (match is null) return null;
        match.Secret.RemainingUses--;
        return (new Subject(match.Role.SubjectType, match.Role.Name), match.Role.TokenTtlSeconds);
    }

    private AppRoleRow FindRole(string name) => db.Set<AppRoleRow>().Find(name)
        ?? throw new AccessException(AccessError.Missing, "AppRole does not exist.", "approle-not-found");
}

internal sealed class AppRoleRow
{
    public required string Name { get; init; }
    public string SubjectType { get; init; } = "approle";
    public required string RoleId { get; init; }
    public int TokenTtlSeconds { get; init; }
    public bool Enabled { get; set; } = true;
}

internal sealed class SecretIdRow
{
    public Guid Accessor { get; init; }
    public required string RoleName { get; init; }
    public required string Hash { get; init; }
    public long ExpiresAtTicks { get; init; }
    public int RemainingUses { get; set; }
    public long? RevokedAtTicks { get; set; }
}
