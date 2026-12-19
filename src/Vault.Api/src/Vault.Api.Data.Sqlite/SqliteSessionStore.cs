using Microsoft.EntityFrameworkCore;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;

namespace Vault.Api.Data.Sqlite;

public sealed class SqliteSessionStore(VaultDbContext db) : ISessionStore
{
    public Subject? FindActiveSession(string tokenHash, DateTimeOffset now) =>
        (from session in db.Set<SessionRow>()
         join subject in db.Set<SubjectRow>() on new { session.SubjectType, session.SubjectName } equals
             new { SubjectType = subject.Type, SubjectName = subject.Name }
         where session.TokenHash == tokenHash && subject.Enabled && session.RevokedAtTicks == null &&
             (session.ExpiresAtTicks == null || session.ExpiresAtTicks > now.UtcTicks)
         select new Subject(subject.Type, subject.Name)).SingleOrDefault();

    public void AddSession(Subject subject, string tokenHash, SessionMethod method, DateTimeOffset expiresAt) =>
        db.Add(new SessionRow
        {
            SubjectType = subject.Type, SubjectName = subject.Name, TokenHash = tokenHash,
            Method = method, ExpiresAtTicks = expiresAt.UtcTicks
        });

    public void RevokeIssuedToken(Subject subject, DateTimeOffset now) =>
        Revoke(Unrevoked(subject).Where(x => x.Method == SessionMethod.Issued || x.Method == SessionMethod.Legacy), now);

    public void RevokeSessions(Subject subject, DateTimeOffset now, SessionMethod? method = null)
    {
        var sessions = Unrevoked(subject);
        if (method.HasValue) sessions = sessions.Where(x => x.Method == method);
        Revoke(sessions, now);
    }

    private IQueryable<SessionRow> Unrevoked(Subject subject) => db.Set<SessionRow>().Where(x =>
        x.SubjectType == subject.Type && x.SubjectName == subject.Name && x.RevokedAtTicks == null);

    private static void Revoke(IQueryable<SessionRow> sessions, DateTimeOffset now) =>
        sessions.ExecuteUpdate(update => update.SetProperty(x => x.RevokedAtTicks, now.UtcTicks));
}

internal sealed class SessionRow
{
    public required string TokenHash { get; init; }
    public required string SubjectType { get; init; }
    public required string SubjectName { get; init; }
    public SessionMethod Method { get; init; }
    public long? ExpiresAtTicks { get; init; }
    public long? RevokedAtTicks { get; set; }
}
