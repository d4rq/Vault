using Microsoft.AspNetCore.Mvc;
using Vault.Api.Contracts.Requests.System;
using Vault.Api.Contracts.Responses.Access;
using Vault.Api.Contracts.Responses.System;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;
using Vault.Api.Infrastructure.Services.Application;
using Vault.Api.Infrastructure.Services.Cryptography;

namespace Vault.Api.Web.Controllers;

[ApiController]
[VaultAccess(VaultAccessMode.System)]
[Route("v1/sys")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SystemController(VaultBarrier barrier, InitShareDelivery delivery, VaultMutations mutations,
    VaultRequest vault) : ControllerBase
{
    [HttpGet("seal-status")]
    public GetSealStatusResponse GetSealStatus()
    {
        var status = barrier.GetStatus();
        return new(status.Initialized, status.Sealed, status.Shares, status.Threshold, status.Progress);
    }

    [HttpPost("init")]
    [RequestSizeLimit(4096)]
    public PostInitResponse PostInit(PostInitRequest request,
        [FromHeader(Name = "X-Vault-Bootstrap-Token")] string? bootstrapToken) =>
        new(barrier.Initialize(request.Shares, request.Threshold, bootstrapToken ?? ""));

    [HttpPost("init/delivery")]
    [RequestSizeLimit(320 * 1024)]
    public IActionResult PostInitDelivery(PostInitDeliveryRequest request,
        [FromHeader(Name = "X-Vault-Bootstrap-Token")] string? bootstrapToken)
    {
        var recipients = request.Recipients.Select(recipient => recipient is null
            ? throw new AccessException(AccessError.Invalid, "Invalid share recipient.")
            : new InitShareRecipient(recipient.Id, recipient.PublicKey, recipient.RetrievalToken)).ToArray();
        barrier.InitializeForDelivery(recipients, request.Threshold, bootstrapToken ?? "");
        return NoContent();
    }

    [HttpGet("init/delivery/{recipientId:guid}")]
    public GetInitSharePackageResponse GetInitSharePackage(Guid recipientId,
        [FromHeader(Name = "X-Vault-Share-Token")] string? token) =>
        new("RSA-OAEP-256", delivery.Retrieve(recipientId, token));

    [HttpPost("init/delivery/{recipientId:guid}/ack")]
    [RequestSizeLimit(4096)]
    public IActionResult PostAcknowledgeShare(Guid recipientId, PostAcknowledgeShareRequest request,
        [FromHeader(Name = "X-Vault-Share-Token")] string? token)
    {
        delivery.Acknowledge(recipientId, token, request.Proof);
        return NoContent();
    }

    [HttpPost("unseal")]
    [RequestSizeLimit(4096)]
    public PostUnsealResponse PostUnseal(PostUnsealRequest request)
    {
        var status = barrier.Unseal(request.Share);
        return new(status.Initialized, status.Sealed, status.Shares, status.Threshold, status.Progress);
    }

    [HttpPost("seal")]
    [VaultAccess(VaultAccessMode.Administrator)]
    public IActionResult PostSeal()
    {
        mutations.Seal(vault.Operation);
        return NoContent();
    }

    [HttpPost("generate-root")]
    [VaultAccess(VaultAccessMode.Quorum)]
    [RequestSizeLimit(16 * 1024)]
    public IActionResult PostGenerateRoot(PostGenerateRootRequest request) =>
        Ok(new PostRotateUserTokenResponse("admin", mutations.RecoverAdministrator(vault.Operation, request.Shares)));
}
