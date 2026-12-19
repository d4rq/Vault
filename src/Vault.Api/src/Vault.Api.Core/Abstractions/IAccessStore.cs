using Vault.Api.Core.Entities;

namespace Vault.Api.Core.Abstractions;

public interface IAccessStore
{
    bool SubjectExists(Subject subject);
    bool IsEnabled(Subject subject);
    byte[]? GetPasswordHash(string name);
    void SetPasswordHash(string name, byte[]? hash);
    bool HasAdministrator();
    bool IsAdministrator(Subject subject);
    void AddSubject(Subject subject, bool administrator = false);
    string[] ListUsers();
    string[] GetSubjectRoles(Subject subject);
    UserDetails GetUser(string name, DateTimeOffset now);
    void UpdateUser(string name, bool? enabled, IReadOnlyDictionary<string, string>? metadata);
    void DeleteUser(string name);
    string[] ListRoles();
    RoleDetails GetRole(string name);
    void AddRole(string name);
    void UpdateRole(string name, string description);
    void DeleteRole(string name);
    string[] ListPolicies();
    PolicyDetails GetPolicy(string name);
    void PutPolicy(string name, PolicyRule[] rules);
    void DeletePolicy(string name);
    void SetRolePolicy(string role, string policy, bool bound);
    void SetSubjectRole(Subject subject, string role, bool bound);
    IEnumerable<PolicyRule> GetRules(Subject subject);
    IEnumerable<AccessGrant> GetGrants(Subject subject);
}
