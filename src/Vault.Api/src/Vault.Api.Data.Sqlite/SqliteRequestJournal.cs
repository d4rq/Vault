using Microsoft.EntityFrameworkCore;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;

namespace Vault.Api.Data.Sqlite;

public sealed class SqliteRequestJournal(VaultDbContext db) : IRequestJournal
{
    public void Append(AuditEvent entry)
    {
        db.ChangeTracker.Clear();
        Stage(entry);
        db.SaveChanges();
    }

    public void Stage(AuditEvent entry)
    {
        db.Add(new AuditRow
        {
            Time = entry.Time.ToUniversalTime(), SubjectType = entry.SubjectType, SubjectName = entry.SubjectName,
            Method = entry.Method, Path = entry.Path, StatusCode = entry.StatusCode, RequestId = entry.RequestId
        });
    }

    public AuditPage Search(AuditQuery query)
    {
        var audit = db.Set<AuditRow>();
        // The journal stores DateTimeOffset as ISO text in UTC. Bind UTC boundaries
        // with the same SQLite type/format and compare them without losing fractional seconds.
        var scoped = (query.From, query.To) switch
        {
            ({ } from, { } to) => audit.FromSql($"SELECT * FROM AuditEvents WHERE Time >= {from} AND Time < {to}"),
            ({ } from, null) => audit.FromSql($"SELECT * FROM AuditEvents WHERE Time >= {from}"),
            (null, { } to) => audit.FromSql($"SELECT * FROM AuditEvents WHERE Time < {to}"),
            _ => audit.AsQueryable()
        };
        var rows = scoped.AsNoTracking();
        if (query.Before is { } before) rows = rows.Where(x => x.Id < before);
        if (query.Through is { } through) rows = rows.Where(x => x.Id <= through);
        if (query.SubjectType is { } type) rows = rows.Where(x => x.SubjectType == type);
        if (query.SubjectName is { } name) rows = rows.Where(x => x.SubjectName == name);
        if (query.Method is { } method) rows = rows.Where(x => x.Method.ToUpper() == method);
        if (query.Path is { } path) rows = rows.Where(x => x.Path.Contains(path));
        if (query.StatusCode is { } status) rows = rows.Where(x => x.StatusCode == status);

        var page = rows.OrderByDescending(x => x.Id).Take(query.Limit + 1)
            .Select(x => new { x.Id, Event = new AuditEvent(x.Time, x.SubjectType, x.SubjectName,
                x.Method, x.Path, x.StatusCode, x.RequestId) }).ToArray();
        var nextBefore = page.Length > query.Limit ? (long?)page[query.Limit - 1].Id : null;
        var snapshot = query.Through ?? (page.Length > 0 ? (long?)page[0].Id : null);
        return new(page.Take(query.Limit).Select(x => x.Event).ToArray(), nextBefore, snapshot);
    }
}

internal sealed class AuditRow
{
    public long Id { get; init; }
    public DateTimeOffset Time { get; init; }
    public string? SubjectType { get; init; }
    public string? SubjectName { get; init; }
    public required string Method { get; init; }
    public required string Path { get; init; }
    public int StatusCode { get; init; }
    public required string RequestId { get; init; }
}
