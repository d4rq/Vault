using Microsoft.AspNetCore.Mvc;
using Vault.Api.Contracts.Requests.Access;
using Vault.Api.Contracts.Responses.Access;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;
using Vault.Api.Infrastructure.Services;
using Vault.Api.Infrastructure.Services.Application;

namespace Vault.Api.Web.Controllers;

[ApiController]
[VaultAccess(VaultAccessMode.Administrator)]
[Route("v1/sys")]
public sealed class AccessController(AccessService access, VaultMutations mutations, VaultRequest vault) : ControllerBase
{
    [HttpPost("bootstrap-admin")]
    [VaultAccess(VaultAccessMode.Bootstrap)]
    public IActionResult PostBootstrapAdmin([FromHeader(Name = "X-Vault-Admin-Bootstrap-Token")] string? token)
    {
        var credential = mutations.BootstrapAdministrator(vault.Operation, token);
        return StatusCode(201, new PostUserResponse("admin", credential));
    }

    [HttpGet("users")]
    public GetAccessListResponse ListUsers() => new(access.ListUsers());

    [HttpGet("users/{name}")]
    public GetUserResponse GetUser(string name)
    {
        var user = access.GetUser(name);
        var grants = access.GetUserGrants(user.Name).Select(grant =>
        {
            var path = grant.Rule.Path;
            var capabilities = path == "sys/audit" ? grant.Rule.Capabilities & Capability.Read :
                path == "sys" || path.StartsWith("sys/", StringComparison.Ordinal) ? Capability.None : grant.Rule.Capabilities;
            return new AccessGrantResponse(grant.Role, grant.Policy, path, Describe(capabilities));
        }).Where(grant => grant.Capabilities.Count > 0).ToArray();
        return new(user.Name, user.Enabled, user.Administrator, user.HasToken, user.HasPassword, user.Metadata, user.Roles, grants);
    }

    [HttpGet("capabilities")]
    [VaultAccess(VaultAccessMode.Authenticated)]
    public GetCapabilitiesResponse GetCapabilities([FromQuery] string? path = null, [FromQuery] bool directory = false)
    {
        if (path is not null && (!VaultPaths.IsPath(path) || path == "sys" || path.StartsWith("sys/", StringComparison.Ordinal)))
            throw new AccessException(AccessError.Invalid, "Expected a secret path including its mount.");
        var rights = access.GetCapabilities(vault.Subject!, path, directory);
        return new(rights.Administrator, rights.AuditRead, Describe(rights.Capabilities), rights.CreateBelow);
    }

    [HttpPost("users/{name}")]
    public IActionResult PostUser(string name) => StatusCode(201, new PostUserResponse(name, mutations.AddUser(vault.Operation, name)));

    [HttpPatch("users/{name}")]
    [RequestSizeLimit(64 * 1024)]
    public IActionResult PatchUser(string name, PatchUserRequest request)
    {
        mutations.UpdateUser(vault.Operation, name, request.Enabled, request.Metadata);
        return NoContent();
    }

    [HttpPost("users/{name}/token/rotate")]
    public IActionResult RotateUserToken(string name) => Ok(new PostRotateUserTokenResponse(name, mutations.RotateUserToken(vault.Operation, name)));

    [HttpPost("users/{name}/token/revoke")]
    public IActionResult RevokeUserToken(string name)
    {
        mutations.RevokeUserToken(vault.Operation, name);
        return NoContent();
    }

    [HttpDelete("users/{name}")]
    public IActionResult DeleteUser(string name)
    {
        mutations.DeleteUser(vault.Operation, name);
        return NoContent();
    }

    [HttpGet("roles")]
    public GetAccessListResponse ListRoles() => new(access.ListRoles());

    [HttpGet("roles/{role}")]
    public GetRoleResponse GetRole(string role)
    {
        var details = access.GetRole(role);
        return new(details.Name, details.Description, details.Policies,
            details.Subjects.Select(x => new RoleSubjectResponse(x.Type, x.Name)).ToArray());
    }

    [HttpPost("roles/{role}")]
    public IActionResult PostRole(string role)
    {
        mutations.AddRole(vault.Operation, role);
        return StatusCode(201);
    }

    [HttpPatch("roles/{role}")]
    [RequestSizeLimit(4096)]
    public IActionResult PatchRole(string role, PatchRoleRequest request)
    {
        mutations.UpdateRole(vault.Operation, role, request.Description);
        return NoContent();
    }

    [HttpDelete("roles/{role}")]
    public IActionResult DeleteRole(string role)
    {
        mutations.DeleteRole(vault.Operation, role);
        return NoContent();
    }

    [HttpGet("policies")]
    public GetAccessListResponse ListPolicies() => new(access.ListPolicies());

    [HttpGet("policies/{name}")]
    public GetPolicyResponse GetPolicy(string name)
    {
        var policy = access.GetPolicy(name);
        return new(policy.Name, policy.Rules.Select(rule => new PolicyRuleResponse(rule.Path,
            Describe(rule.Capabilities))).ToArray(), policy.Roles);
    }

    [HttpDelete("policies/{name}")]
    public IActionResult DeletePolicy(string name)
    {
        mutations.DeletePolicy(vault.Operation, name);
        return NoContent();
    }

    [HttpPut("policies/{name}")]
    [RequestSizeLimit(128 * 1024)]
    public IActionResult PutPolicy(string name, PutPolicyRequest request)
    {
        var rules = request.Rules.Select(rule =>
        {
            if (rule?.Capabilities is not { Length: > 0 and <= 5 })
                throw new AccessException(AccessError.Invalid, "Invalid policy rules.");
            return new PolicyRule(rule.Path, rule.Capabilities.Select(ParseCapability).Aggregate(Capability.None, (a, b) => a | b));
        }).ToArray();
        mutations.PutPolicy(vault.Operation, name, rules);
        return NoContent();
    }

    [HttpPut("roles/{role}/policies/{policy}")]
    public IActionResult PutRolePolicy(string role, string policy) => RolePolicy(role, policy, true);

    [HttpDelete("roles/{role}/policies/{policy}")]
    public IActionResult DeleteRolePolicy(string role, string policy) => RolePolicy(role, policy, false);

    [HttpPut("subjects/{type}/{name}/roles/{role}")]
    public IActionResult PutSubjectRole(string type, string name, string role) => SubjectRole(type, name, role, true);

    [HttpDelete("subjects/{type}/{name}/roles/{role}")]
    public IActionResult DeleteSubjectRole(string type, string name, string role) => SubjectRole(type, name, role, false);

    private IActionResult RolePolicy(string role, string policy, bool bound)
    {
        mutations.SetRolePolicy(vault.Operation, role, policy, bound);
        return NoContent();
    }

    private IActionResult SubjectRole(string type, string name, string role, bool bound)
    {
        mutations.SetSubjectRole(vault.Operation, type, name, role, bound);
        return NoContent();
    }

    private static string[] Describe(Capability capabilities) => Enum.GetValues<Capability>()
        .Where(cap => cap != Capability.None && (capabilities & cap) == cap)
        .Select(cap => cap.ToString().ToLowerInvariant()).ToArray();

    private static Capability ParseCapability(string value) => value switch
    {
        "list" => Capability.List, "create" => Capability.Create, "read" => Capability.Read,
        "update" => Capability.Update, "delete" => Capability.Delete,
        _ => throw new AccessException(AccessError.Invalid, "Unknown capability.")
    };
}
