using Vault.Api.Core.Entities;

namespace Vault.Api.Core.Abstractions;

public interface ISessionStore
{
    Subject? FindActiveSession(string tokenHash, DateTimeOffset now);
    void AddSession(Subject subject, string tokenHash, SessionMethod method, DateTimeOffset expiresAt);
    void RevokeIssuedToken(Subject subject, DateTimeOffset now);
    void RevokeSessions(Subject subject, DateTimeOffset now, SessionMethod? method = null);
}
