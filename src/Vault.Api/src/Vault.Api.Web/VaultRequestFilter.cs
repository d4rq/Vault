using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Vault.Api.Core.Abstractions;
using Vault.Api.Infrastructure.Services.Application;

namespace Vault.Api.Web;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class VaultAccessAttribute(VaultAccessMode mode) : Attribute
{
    public VaultAccessMode Mode { get; } = mode;
    public string? Challenge { get; init; }
}

public sealed class VaultRequestFilter(VaultRequest request, IVaultUnitOfWork work) : IAsyncActionFilter, IAsyncResourceFilter
{
    // Run before MVC's validation filter so validation failures are audited.
    public const int FilterOrder = -3000;

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var http = context.HttpContext;
        var limit = http.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize;
        if (limit is { } bytes && http.Request.ContentLength > bytes)
        {
            // Reject a known oversized body before model binding asks Kestrel to read it.
            http.Response.Headers.CacheControl = "no-store";
            context.Result = VaultRequest.Problem(413, "request-too-large", "The request body is too large.");
            return;
        }

        await next();
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        request.Initialize(context);
        IActionResult? result;
        ActionExecutedContext? executed = null;
        try
        {
            using var snapshot = request.UsesReadSnapshot ? work.BeginRead() : null;
            request.CheckAccess();
            executed = await next();
            if (executed.Exception is { } exception && !executed.ExceptionHandled)
            {
                executed.Result = request.Error(exception);
                executed.ExceptionHandled = true;
            }
            result = executed.Result is UnsupportedMediaTypeResult
                ? VaultRequest.Problem(415, "unsupported-media-type", "A JSON request body is required.")
                : executed.Result;
        }
        catch (Exception exception)
        {
            result = request.Error(exception);
        }

        var auditFailure = request.Audit(result);
        if (executed is null) context.Result = auditFailure ?? result;
        else executed.Result = auditFailure ?? result;
    }
}
