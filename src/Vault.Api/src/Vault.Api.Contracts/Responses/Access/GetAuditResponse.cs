namespace Vault.Api.Contracts.Responses.Access;

public sealed record GetAuditResponse(IReadOnlyList<AuditEntryResponse> Events, string? NextBefore, string? Through);
public sealed record AuditEntryResponse(DateTimeOffset Time, string? SubjectType, string? SubjectName,
    string Method, string Path, int StatusCode, string RequestId);
