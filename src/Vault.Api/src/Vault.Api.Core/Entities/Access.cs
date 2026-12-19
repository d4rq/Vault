namespace Vault.Api.Core.Entities;

[Flags]
public enum Capability
{
    None = 0, List = 1, Create = 2, Read = 4, Update = 8, Delete = 16
}

public sealed record Subject(string Type, string Name);
public sealed record PolicyRule(string Path, Capability Capabilities);
public sealed record AccessGrant(string Role, string Policy, PolicyRule Rule);
public sealed record UserDetails(string Name, bool Enabled, bool Administrator, bool HasToken, bool HasPassword,
    IReadOnlyDictionary<string, string> Metadata, string[] Roles);
public sealed record RoleDetails(string Name, string Description, string[] Policies, Subject[] Subjects);
public sealed record PolicyDetails(string Name, PolicyRule[] Rules, string[] Roles);
public sealed record AuditEvent(DateTimeOffset Time, string? SubjectType, string? SubjectName,
    string Method, string Path, int StatusCode, string RequestId);
