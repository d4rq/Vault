using System.Net.Http.Headers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;
using Vault.Api.Infrastructure.Services;
using Vault.Api.Infrastructure.Services.Application;

namespace Vault.Api.Web;

public sealed class VaultRequest(VaultAuthorization authorization, VaultMutations mutations, IRequestJournal journal,
    TimeProvider clock, ILogger<VaultRequest> logger)
{
    private HttpContext _http = null!;
    private VaultAccessMode _mode;
    private bool _audited;

    public Subject? Subject { get; private set; }
    internal bool UsesReadSnapshot => _mode != VaultAccessMode.System &&
        (HttpMethods.IsGet(_http.Request.Method) || _http.Request.Method == "LIST");

    internal void Initialize(ActionExecutingContext context)
    {
        _http = context.HttpContext;
        _http.Response.Headers.CacheControl = "no-store";
        _mode = context.ActionDescriptor.EndpointMetadata.OfType<VaultAccessAttribute>().LastOrDefault()?.Mode
                ?? VaultAccessMode.Authenticated;
    }

    public VaultOperation Operation
    {
        get
        {
            var path = (_http.Request.Path.Value ?? "").Trim('/');
            var bearer = AuthenticationHeaderValue.TryParse(_http.Request.Headers.Authorization, out var header) &&
                header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ? header.Parameter : null;
            return new(_mode, bearer, _http.Request.Method,
                VaultPaths.IsPath(path, maxLength: 600) ? "/" + path : "<invalid-path>", _http.TraceIdentifier);
        }
    }

    internal void CheckAccess()
    {
        var operation = Operation;
        Subject = authorization.Authenticate(operation);
        authorization.Authorize(operation, Subject);
    }

    internal ObjectResult? Audit(IActionResult? result)
    {
        if (_audited || mutations.Committed) return null;
        try
        {
            journal.Append(Entry(result));
        }
        catch (Exception exception)
        {
            LogAuditFailure(exception);
            // Preserve a rejection and the outcome of operator actions outside the write transaction.
            if (_mode != VaultAccessMode.System && !mutations.Sealed && Status(result) < 400) return AuditProblem();
        }
        return null;
    }

    internal ObjectResult Error(Exception exception)
    {
        if (exception is BadHttpRequestException { StatusCode: 413 })
            return Problem(413, "request-too-large", "The request body is too large.");
        if (exception is AuditCommitException audit)
        {
            LogAuditFailure(audit.InnerException!);
            _audited = true;
            return AuditProblem();
        }
        if (exception is AccessException accessError)
        {
            if (accessError.Problem == "invalid-bearer")
            {
                Subject = null;
                _http.Response.Headers.WWWAuthenticate = "Bearer";
            }
            else if (accessError.Error == AccessError.Unauthorized && _mode == VaultAccessMode.Login &&
                     _http.GetEndpoint()?.Metadata.GetMetadata<VaultAccessAttribute>()?.Challenge is { } challenge)
                _http.Response.Headers.WWWAuthenticate = challenge;
            var (status, type) = accessError.Error switch
            {
                AccessError.Invalid => (400, "invalid-request"),
                AccessError.Unauthorized => (401, "invalid-credentials"),
                AccessError.Forbidden => (403, "capability-denied"),
                AccessError.Missing => (404, "resource-not-found"),
                _ => (409, "conflict")
            };
            return Problem(status, accessError.Problem ?? type, accessError.Message);
        }
        if (exception is VaultException vaultError)
        {
            var (status, type) = vaultError.Error switch
            {
                VaultError.Sealed => (503, "sealed"),
                VaultError.InvalidBootstrapToken => (403, "invalid-bootstrap"),
                VaultError.AlreadyInitialized => (409, "already-initialized"),
                VaultError.NotInitialized => (409, "not-initialized"),
                VaultError.InvalidSealParameters => (400, "invalid-seal-parameters"),
                VaultError.InvalidShare => (400, "invalid-share"),
                VaultError.InvalidShareSet => (400, "invalid-share-set"),
                _ => (500, "internal-error")
            };
            return Problem(status, type, vaultError.Message);
        }
        logger.LogError("Vault request failed with {ExceptionType}.", exception.GetType().Name);
        return Problem(500, "internal-error", "Vault request failed.");
    }

    internal static string ProblemType(string type) => "urn:vault-api:problem:" + type;

    internal static ObjectResult Problem(int status, string type, string detail) =>
        new(new ProblemDetails { Status = status, Type = ProblemType(type), Detail = detail })
        {
            StatusCode = status,
            ContentTypes = { "application/problem+json" }
        };

    private ObjectResult AuditProblem()
    {
        _http.Response.Headers.Remove("X-Vault-Secret-Version");
        return Problem(500, "audit-unavailable", "Vault request failed.");
    }

    private AuditEvent Entry(IActionResult? result)
    {
        var operation = Operation;
        return new(clock.GetUtcNow(), Subject?.Type, Subject?.Name, operation.Method, operation.Path, Status(result),
            operation.RequestId);
    }

    private static int Status(IActionResult? result) => (result as IStatusCodeActionResult)?.StatusCode ?? 200;

    private void LogAuditFailure(Exception exception) =>
        logger.LogError("Vault request audit could not be saved ({ExceptionType}).", exception.GetType().Name);
}
