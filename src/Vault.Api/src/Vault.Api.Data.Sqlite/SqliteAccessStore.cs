using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;

namespace Vault.Api.Data.Sqlite;

public sealed class SqliteAccessStore(VaultDbContext db) : IAccessStore
{
    public bool SubjectExists(Subject subject) => db.Set<SubjectRow>().Find(subject.Type, subject.Name) is not null;
    public bool IsEnabled(Subject subject) => db.Set<SubjectRow>().Any(x =>
        x.Type == subject.Type && x.Name == subject.Name && x.Enabled);
    public byte[]? GetPasswordHash(string name) => db.Set<SubjectRow>()
        .Where(x => x.Type == "user" && x.Name == name && x.Enabled && !x.Administrator)
        .Select(x => x.PasswordHash).SingleOrDefault();

    public void SetPasswordHash(string name, byte[]? hash)
    {
        var user = FindUserByName(name);
        if (user.Administrator) throw ProtectedAdministrator();
        user.PasswordHash = hash;
    }

    public bool HasAdministrator() => db.Set<SubjectRow>().Any(x => x.Administrator);
    public bool IsAdministrator(Subject subject) => db.Set<SubjectRow>().Any(x => x.Type == subject.Type && x.Name == subject.Name && x.Administrator);

    public void AddSubject(Subject subject, bool administrator = false)
    {
        if (SubjectExists(subject)) throw new AccessException(AccessError.Conflict, "Subject already exists.", "subject-exists");
        db.Add(new SubjectRow { Type = subject.Type, Name = subject.Name, Administrator = administrator });
    }

    public string[] ListUsers() => db.Set<SubjectRow>().Where(x => x.Type == "user").OrderBy(x => x.Name)
        .Select(x => x.Name).ToArray();

    public string[] GetSubjectRoles(Subject subject) => db.Set<SubjectRoleRow>()
        .Where(x => x.Type == subject.Type && x.Name == subject.Name)
        .OrderBy(x => x.Role).Select(x => x.Role).ToArray();

    public UserDetails GetUser(string name, DateTimeOffset now)
    {
        var row = FindUserByName(name);
        var roles = GetSubjectRoles(new Subject("user", name));
        var hasToken = db.Set<SessionRow>().Any(x => x.SubjectType == "user" && x.SubjectName == name &&
            (x.Method == SessionMethod.Legacy || x.Method == SessionMethod.Issued) &&
            x.RevokedAtTicks == null && (x.ExpiresAtTicks == null || x.ExpiresAtTicks > now.UtcTicks));
        return new(row.Name, row.Enabled, row.Administrator, hasToken, row.PasswordHash is not null,
            JsonSerializer.Deserialize<Dictionary<string, string>>(row.MetadataJson)!, roles);
    }

    public void UpdateUser(string name, bool? enabled, IReadOnlyDictionary<string, string>? metadata)
    {
        var row = FindUserByName(name);
        if (row.Administrator && enabled == false) throw ProtectedAdministrator();
        if (enabled is { } value) row.Enabled = value;
        if (metadata is not null) row.MetadataJson = JsonSerializer.Serialize(metadata);
    }

    public void DeleteUser(string name)
    {
        var row = FindUserByName(name);
        if (row.Administrator) throw ProtectedAdministrator();
        db.Remove(row);
    }

    public string[] ListRoles() => db.Set<RoleRow>().OrderBy(x => x.Name).Select(x => x.Name).ToArray();

    public RoleDetails GetRole(string name)
    {
        var row = FindRole(name);
        var policies = db.Set<RolePolicyRow>().Where(x => x.Role == name).OrderBy(x => x.Policy)
            .Select(x => x.Policy).ToArray();
        var subjects = db.Set<SubjectRoleRow>().Where(x => x.Role == name).OrderBy(x => x.Type).ThenBy(x => x.Name)
            .Select(x => new Subject(x.Type, x.Name)).ToArray();
        return new(row.Name, row.Description, policies, subjects);
    }

    public void AddRole(string name)
    {
        if (db.Set<RoleRow>().Find(name) is not null) throw new AccessException(AccessError.Conflict, "Role already exists.", "role-exists");
        db.Add(new RoleRow { Name = name });
    }

    public void UpdateRole(string name, string description) => FindRole(name).Description = description;
    public void DeleteRole(string name) => db.Remove(FindRole(name));

    public string[] ListPolicies() => db.Set<PolicyRow>().OrderBy(x => x.Name).Select(x => x.Name).ToArray();

    public PolicyDetails GetPolicy(string name)
    {
        var row = FindPolicy(name);
        var roles = db.Set<RolePolicyRow>().Where(x => x.Policy == name).OrderBy(x => x.Role)
            .Select(x => x.Role).ToArray();
        return new(row.Name, JsonSerializer.Deserialize<PolicyRule[]>(row.RulesJson)!, roles);
    }

    public void PutPolicy(string name, PolicyRule[] rules)
    {
        var json = JsonSerializer.Serialize(rules);
        if (db.Set<PolicyRow>().Find(name) is { } row) row.RulesJson = json;
        else db.Add(new PolicyRow { Name = name, RulesJson = json });
    }

    public void DeletePolicy(string name) => db.Remove(FindPolicy(name));

    private SubjectRow FindUserByName(string name) => db.Set<SubjectRow>().Find("user", name)
        ?? throw new AccessException(AccessError.Missing, "User does not exist.");
    private RoleRow FindRole(string name) => db.Set<RoleRow>().Find(name)
        ?? throw new AccessException(AccessError.Missing, "Role does not exist.");
    private PolicyRow FindPolicy(string name) => db.Set<PolicyRow>().Find(name)
        ?? throw new AccessException(AccessError.Missing, "Policy does not exist.");
    private static AccessException ProtectedAdministrator() => new(AccessError.Conflict, "The built-in administrator cannot be disabled, deleted or left without a token.", "protected-administrator");

    public void SetRolePolicy(string role, string policy, bool bound)
    {
        if (db.Set<RoleRow>().Find(role) is null || db.Set<PolicyRow>().Find(policy) is null)
            throw new AccessException(AccessError.Missing, "Role or policy does not exist.");
        var row = db.Set<RolePolicyRow>().Find(role, policy);
        if (bound && row is null) db.Add(new RolePolicyRow { Role = role, Policy = policy });
        if (!bound && row is not null) db.Remove(row);
    }

    public void SetSubjectRole(Subject subject, string role, bool bound)
    {
        if (!SubjectExists(subject) || db.Set<RoleRow>().Find(role) is null)
            throw new AccessException(AccessError.Missing, "Subject or role does not exist.");
        var row = db.Set<SubjectRoleRow>().Find(subject.Type, subject.Name, role);
        if (bound && row is null) db.Add(new SubjectRoleRow { Type = subject.Type, Name = subject.Name, Role = role });
        if (!bound && row is not null) db.Remove(row);
    }

    private IQueryable<BoundPolicy> BoundPolicies(Subject subject) =>
                       from binding in db.Set<SubjectRoleRow>()
                       where binding.Type == subject.Type && binding.Name == subject.Name
                       join rolePolicy in db.Set<RolePolicyRow>() on binding.Role equals rolePolicy.Role
                       join policy in db.Set<PolicyRow>() on rolePolicy.Policy equals policy.Name
                       select new BoundPolicy(binding.Role, policy.Name, policy.RulesJson);

    private sealed record BoundPolicy(string Role, string Name, string RulesJson);

    public IEnumerable<PolicyRule> GetRules(Subject subject) => BoundPolicies(subject).Select(x => x.RulesJson)
        .Distinct().AsEnumerable().SelectMany(json => JsonSerializer.Deserialize<PolicyRule[]>(json)!);

    public IEnumerable<AccessGrant> GetGrants(Subject subject) => BoundPolicies(subject).AsEnumerable()
        .OrderBy(x => x.Role, StringComparer.Ordinal).ThenBy(x => x.Name, StringComparer.Ordinal)
        .SelectMany(policy => JsonSerializer.Deserialize<PolicyRule[]>(policy.RulesJson)!
            .Select(rule => new AccessGrant(policy.Role, policy.Name, rule)));
}

internal sealed class SubjectRow
{
    public required string Type { get; init; }
    public required string Name { get; init; }
    public bool Administrator { get; init; }
    public byte[]? PasswordHash { get; set; }
    public bool Enabled { get; set; } = true;
    public string MetadataJson { get; set; } = "{}";
}

internal sealed class RoleRow
{
    public required string Name { get; init; }
    public string Description { get; set; } = "";
}
internal sealed class PolicyRow
{
    public required string Name { get; init; }
    public required string RulesJson { get; set; }
}

internal sealed class RolePolicyRow
{
    public required string Role { get; init; }
    public required string Policy { get; init; }
}

internal sealed class SubjectRoleRow
{
    public required string Type { get; init; }
    public required string Name { get; init; }
    public required string Role { get; init; }
}
