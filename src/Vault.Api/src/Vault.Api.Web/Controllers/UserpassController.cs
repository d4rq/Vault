using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Vault.Api.Contracts.Requests.Auth;
using Vault.Api.Contracts.Responses.Auth;
using Vault.Api.Infrastructure.Services.Application;

namespace Vault.Api.Web.Controllers;

[ApiController]
[VaultAccess(VaultAccessMode.Administrator)]
[Route("v1/auth/userpass")]
[RequestSizeLimit(8192)]
public sealed class UserpassController(UserpassService userpass, VaultRequest vault,
    PartitionedRateLimiter<string> limiter) : ControllerBase
{
    [HttpPut("users/{name}/password")]
    public IActionResult PutPassword(string name, PutUserpassPasswordRequest request)
    {
        userpass.SetPassword(vault.Operation, name, request.Password);
        return NoContent();
    }

    [HttpDelete("users/{name}/password")]
    public IActionResult DeletePassword(string name)
    {
        userpass.DeletePassword(vault.Operation, name);
        return NoContent();
    }

    [HttpPost("login")]
    [VaultAccess(VaultAccessMode.Login, Challenge = "Vault-Userpass")]
    public IActionResult Login(PostUserpassLoginRequest request)
    {
        using var lease = limiter.AttemptAcquire(HttpContext.Connection.RemoteIpAddress?.ToString() ?? "local");
        if (!lease.IsAcquired)
            return VaultRequest.Problem(429, "login-rate-limited", "Too many login attempts. Try again later.");
        var issued = userpass.Login(vault.Operation, request.Username, request.Password);
        return Ok(new PostUserpassLoginResponse(issued.Token, issued.ExpiresAt));
    }
}
