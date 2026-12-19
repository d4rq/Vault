using Microsoft.AspNetCore.Mvc;
using Vault.Api.Contracts.Requests.Auth;
using Vault.Api.Contracts.Responses.Auth;
using Vault.Api.Contracts.Responses.Access;
using Vault.Api.Infrastructure.Services.Application;

namespace Vault.Api.Web.Controllers;

[ApiController]
[VaultAccess(VaultAccessMode.Administrator)]
[Route("v1/auth/approle")]
public sealed class AppRoleController(AppRoleService appRole, VaultMutations mutations, VaultRequest vault) : ControllerBase
{
    [HttpPost("roles/{name}")]
    [RequestSizeLimit(4096)]
    public IActionResult PostRole(string name, PostAppRoleRequest request)
    {
        var role = mutations.CreateAppRole(vault.Operation, name, request.TokenTtlSeconds);
        return StatusCode(201, new AppRoleResponse(name, role.RoleId, role.Enabled, role.TokenTtlSeconds));
    }

    [HttpGet("roles")]
    public GetAccessListResponse ListRoles() => new(appRole.List());

    [HttpGet("roles/{name}")]
    public GetAppRoleResponse GetRole(string name)
    {
        var role = appRole.Get(name);
        return new(name, role.RoleId, role.Enabled, role.TokenTtlSeconds, role.Roles,
            role.SecretIds.Select(id => new GetSecretIdResponse(id.Accessor, id.ExpiresAt, id.RemainingUses)).ToArray());
    }

    [HttpPatch("roles/{name}")]
    [RequestSizeLimit(4096)]
    public IActionResult PatchRole(string name, PatchAppRoleRequest request)
    {
        mutations.SetAppRoleEnabled(vault.Operation, name, request.Enabled!.Value);
        return NoContent();
    }

    [HttpPost("roles/{name}/secret-ids")]
    [RequestSizeLimit(4096)]
    public IActionResult PostSecretId(string name, PostSecretIdRequest request)
    {
        var issued = mutations.IssueSecretId(vault.Operation, name, request.TtlSeconds, request.MaxUses);
        return StatusCode(201, new PostSecretIdResponse(issued.SecretId, issued.Accessor, issued.ExpiresAt));
    }

    [HttpDelete("roles/{name}/secret-ids/{accessor:guid}")]
    public IActionResult DeleteSecretId(string name, Guid accessor)
    {
        mutations.RevokeSecretId(vault.Operation, name, accessor);
        return NoContent();
    }

    [HttpPost("login")]
    [VaultAccess(VaultAccessMode.Login, Challenge = "Vault-AppRole")]
    [RequestSizeLimit(4096)]
    public IActionResult Login(PostAppRoleLoginRequest request)
    {
        var issued = mutations.Login(vault.Operation, request.RoleId, request.SecretId);
        return Ok(new PostAppRoleLoginResponse(issued.Token, issued.ExpiresAt));
    }
}
