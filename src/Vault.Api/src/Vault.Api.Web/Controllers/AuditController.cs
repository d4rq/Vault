using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Vault.Api.Contracts.Responses.Access;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Exceptions;
using Vault.Api.Infrastructure.Services;
using Vault.Api.Infrastructure.Services.Application;

namespace Vault.Api.Web.Controllers;

[ApiController]
[VaultAccess(VaultAccessMode.Authenticated)]
[Route("v1/sys/audit")]
public sealed class AuditController(AccessService access, IRequestJournal journal, VaultRequest vault) : ControllerBase
{
    [HttpGet]
    public ActionResult<GetAuditResponse> GetAudit([FromQuery] int limit = 100, [FromQuery] long? before = null,
        [FromQuery(Name = "subject")] string? subjectFilter = null, [FromQuery] string? method = null,
        [FromQuery] string? path = null, [FromQuery] int? statusCode = null,
        [FromQuery] string? from = null, [FromQuery] string? to = null, [FromQuery] long? through = null)
    {
        if (!access.CanReadAudit(vault.Subject!)) return VaultRequest.Problem(403, "capability-denied", "Audit read capability is required.");
        if (limit is < 1 or > 500) throw new AccessException(AccessError.Invalid, "Expected 1 <= limit <= 500.");
        if (before is <= 0 || through is <= 0) throw new AccessException(AccessError.Invalid, "Cursors must be positive.");
        if (statusCode is < 100 or > 599) throw new AccessException(AccessError.Invalid, "Expected 100 <= statusCode <= 599.");
        if (path?.Length > 601) throw new AccessException(AccessError.Invalid, "Path filter is too long.");
        if (method is not null && (method.Length > 32 || method.Any(c =>
            !char.IsAsciiLetterOrDigit(c) && !"!#$%&'*+-.^_`|~".Contains(c))))
            throw new AccessException(AccessError.Invalid, "Invalid HTTP method filter.");

        string? type = null, name = null;
        if (subjectFilter is not null)
        {
            var parts = subjectFilter.Split('/', 2);
            name = VaultPaths.Name(parts[^1]);
            if (parts.Length == 2) type = VaultPaths.Name(parts[0]);
        }
        var start = ParseAuditTime(from);
        var end = ParseAuditTime(to);
        if (start >= end) throw new AccessException(AccessError.Invalid, "The start time must precede the end time.");
        var page = journal.Search(new(limit, before, through, type, name, method?.ToUpperInvariant(), path, statusCode, start, end));
        return new GetAuditResponse(page.Events.Select(x =>
            new AuditEntryResponse(x.Time, x.SubjectType, x.SubjectName, x.Method, x.Path, x.StatusCode, x.RequestId)).ToArray(),
            page.NextBefore?.ToString(CultureInfo.InvariantCulture), page.Through?.ToString(CultureInfo.InvariantCulture));
    }

    private static readonly string[] AuditTimeFormats =
        ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"];

    private static DateTimeOffset? ParseAuditTime(string? value)
    {
        if (value is null) return null;
        if (value.Length <= 33 && DateTimeOffset.TryParseExact(value, AuditTimeFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant)) return instant;
        throw new AccessException(AccessError.Invalid, "Expected an ISO date and time for the audit range.");
    }
}
