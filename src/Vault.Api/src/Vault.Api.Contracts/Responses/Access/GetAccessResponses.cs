namespace Vault.Api.Contracts.Responses.Access;

public sealed record GetAccessListResponse(IReadOnlyList<string> Names);
public sealed record GetUserResponse(string Name, bool Enabled, bool Administrator, bool HasToken, bool HasPassword,
    IReadOnlyDictionary<string, string> Metadata, IReadOnlyList<string> Roles, IReadOnlyList<AccessGrantResponse> Grants);
public sealed record AccessGrantResponse(string Role, string Policy, string Path, IReadOnlyList<string> Capabilities);
public sealed record GetRoleResponse(string Name, string Description, IReadOnlyList<string> Policies,
    IReadOnlyList<RoleSubjectResponse> Subjects);
public sealed record RoleSubjectResponse(string Type, string Name);
public sealed record GetPolicyResponse(string Name, IReadOnlyList<PolicyRuleResponse> Rules, IReadOnlyList<string> Roles);
public sealed record PolicyRuleResponse(string Path, IReadOnlyList<string> Capabilities);
public sealed record PostRotateUserTokenResponse(string Name, string Token);
