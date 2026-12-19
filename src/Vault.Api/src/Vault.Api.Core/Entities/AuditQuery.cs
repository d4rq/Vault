namespace Vault.Api.Core.Entities;

public sealed record AuditQuery(int Limit, long? Before, long? Through, string? SubjectType, string? SubjectName,
    string? Method, string? Path, int? StatusCode, DateTimeOffset? From, DateTimeOffset? To);

public sealed record AuditPage(IReadOnlyList<AuditEvent> Events, long? NextBefore, long? Through);
