using System.Security.Cryptography;
using System.Text;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;
using Vault.Api.Infrastructure.Services;

namespace Vault.Api.Infrastructure.Services.Application;

public sealed class AccessService(IAccessStore store, SessionService sessions, TimeProvider clock)
{
    public bool IsAdministrator(Subject subject) => store.IsAdministrator(subject);

    public bool Allows(Subject subject, string path, Capability capability) =>
        IsAdministrator(subject) || VaultPaths.Allows(store.GetRules(subject), path, capability);

    public (bool Administrator, bool AuditRead, Capability Capabilities, bool CreateBelow) GetCapabilities(
        Subject subject, string? path, bool directory)
    {
        var administrator = IsAdministrator(subject);
        var rules = administrator ? [] : store.GetRules(subject).ToArray();
        var capabilities = Capability.None;
        var createBelow = false;
        if (path is not null)
        {
            foreach (var capability in Enum.GetValues<Capability>())
                if (capability != Capability.None && (administrator || VaultPaths.Allows(rules, path, capability)))
                    capabilities |= capability;

            var prefix = path + "/";
            createBelow = directory && path.Length <= 510 && (administrator || rules.Any(rule =>
                (rule.Capabilities & Capability.Create) != 0 && (rule.Path == "*" ||
                    (rule.Path.EndsWith("/*", StringComparison.Ordinal)
                        ? prefix.StartsWith(rule.Path[..^1], StringComparison.Ordinal) ||
                          (rule.Path.StartsWith(prefix, StringComparison.Ordinal) && rule.Path.Length <= 512)
                        : rule.Path.StartsWith(prefix, StringComparison.Ordinal)))));
        }
        return (administrator, administrator || RulesAllowAudit(rules), capabilities, createBelow);
    }

    public IEnumerable<AccessGrant> GetUserGrants(string name) => store.GetGrants(new Subject("user", name));

    public string[] Browse(Subject subject, IBrowsableSecretEngine engine, string directory)
    {
        if (IsAdministrator(subject)) return engine.ListVisible(directory, (_, _) => true);

        var root = directory.Length == 0 ? engine.Mount : $"{engine.Mount}/{directory}";
        var prefix = root + "/";
        var rules = store.GetRules(subject).Where(rule =>
            (rule.Capabilities & (Capability.Read | Capability.List)) != 0).ToArray();
        var canListDirectory = VaultPaths.Allows(rules, root, Capability.List);
        var relevant = rules.Where(rule => rule.Path.StartsWith(prefix, StringComparison.Ordinal) ||
            (rule.Path == "*" || (rule.Path.EndsWith("/*", StringComparison.Ordinal) &&
                prefix.StartsWith(rule.Path[..^1], StringComparison.Ordinal)))).ToArray();
        if (relevant.Length == 0) return canListDirectory ? engine.List(directory) : [];

        var listable = new Dictionary<string, bool>(StringComparer.Ordinal);
        return engine.ListVisible(directory, (key, available) =>
        {
            var full = $"{engine.Mount}/{key}";
            if (VaultPaths.Allows(relevant, full, Capability.Read)) return true;
            // Keep history reachable without disclosing unavailable secrets to list-only callers.
            if (!available) return false;
            if (canListDirectory) return true;
            // Check only parents below the requested directory. LIST on an ancestor
            // outside that directory must not disclose the contents of this one.
            for (var slash = full.LastIndexOf('/'); slash > root.Length; slash = full.LastIndexOf('/', slash - 1))
            {
                var parent = full[..slash];
                if (!listable.TryGetValue(parent, out var allowed))
                    listable[parent] = allowed = VaultPaths.Allows(relevant, parent, Capability.List);
                if (allowed) return true;
            }
            return false;
        });
    }

    public bool CanReadAudit(Subject subject) => IsAdministrator(subject) || RulesAllowAudit(store.GetRules(subject));

    private static bool RulesAllowAudit(IEnumerable<PolicyRule> rules) =>
        rules.Any(rule => rule.Path == "sys/audit" && (rule.Capabilities & Capability.Read) != 0);

    public string[] ListUsers() => store.ListUsers();
    public UserDetails GetUser(string name) => store.GetUser(VaultPaths.Name(name), clock.GetUtcNow());

    internal void UpdateUser(string name, bool? enabled, IReadOnlyDictionary<string, string>? metadata)
    {
        if (enabled is null && metadata is null)
            throw new AccessException(AccessError.Invalid, "Supply enabled or metadata.");
        if (metadata is not null && (metadata.Count > 32 || metadata.Any(item =>
            !VaultPaths.IsName(item.Key) || item.Value is null || item.Value.Length > 256)))
            throw new AccessException(AccessError.Invalid, "Invalid user metadata.");
        store.UpdateUser(VaultPaths.Name(name), enabled, metadata);
    }

    internal string RotateUserToken(string name)
    {
        var user = GetUser(name);
        var subject = new Subject("user", user.Name);
        sessions.RevokeIssuedToken(subject);
        return sessions.Issue(subject, SessionMethod.Issued, SessionService.IssuedTokenLifetime).Token;
    }

    internal void RevokeUserToken(string name)
    {
        var user = GetUser(name);
        if (user.Administrator) throw new AccessException(AccessError.Conflict,
            "The built-in administrator cannot be disabled, deleted or left without a token.", "protected-administrator");
        sessions.RevokeIssuedToken(new Subject("user", user.Name));
    }

    internal void DeleteUser(string name) => store.DeleteUser(VaultPaths.Name(name));

    internal string AddUser(string name, bool administrator = false)
    {
        var subject = new Subject("user", VaultPaths.Name(name));
        store.AddSubject(subject, administrator);
        return sessions.Issue(subject, SessionMethod.Issued, SessionService.IssuedTokenLifetime).Token;
    }

    public string[] ListRoles() => store.ListRoles();
    public RoleDetails GetRole(string role) => store.GetRole(VaultPaths.Name(role));
    internal void AddRole(string role) => store.AddRole(VaultPaths.Name(role));
    internal void UpdateRole(string role, string description) => store.UpdateRole(VaultPaths.Name(role), description);
    internal void DeleteRole(string role) => store.DeleteRole(VaultPaths.Name(role));
    public string[] ListPolicies() => store.ListPolicies();
    public PolicyDetails GetPolicy(string name) => store.GetPolicy(VaultPaths.Name(name));
    internal void DeletePolicy(string name) => store.DeletePolicy(VaultPaths.Name(name));

    internal void PutPolicy(string name, PolicyRule[] rules)
    {
        const Capability all = Capability.List | Capability.Create | Capability.Read | Capability.Update | Capability.Delete;
        if (rules.Length > 128 || rules.Any(rule => !VaultPaths.IsPolicyPath(rule.Path) ||
            rule.Capabilities == Capability.None || (rule.Capabilities & ~all) != 0))
            throw new AccessException(AccessError.Invalid, "Invalid policy rules.");
        store.PutPolicy(VaultPaths.Name(name), rules);
    }

    internal void SetRolePolicy(string role, string policy, bool bound) =>
        store.SetRolePolicy(VaultPaths.Name(role), VaultPaths.Name(policy), bound);

    internal void SetSubjectRole(string type, string name, string role, bool bound) =>
        store.SetSubjectRole(new Subject(VaultPaths.Name(type), VaultPaths.Name(name)), VaultPaths.Name(role), bound);
}

public sealed class AdminBootstrap
{
    private byte[]? _tokenHash;

    // Called once by the host before it accepts requests, including when upgrading an existing seal.
    public string? Prepare(IAccessStore store)
    {
        if (store.HasAdministrator()) return null;
        var token = SessionService.NewCredential();
        _tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return token;
    }

    public bool Matches(string token) => token.Length == 64 && _tokenHash is not null &&
        CryptographicOperations.FixedTimeEquals(_tokenHash, SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
