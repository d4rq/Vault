using System.Security.Cryptography;
using System.Text;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;

namespace Vault.Api.Infrastructure.Services.Application;

public sealed class SessionService(ISessionStore store, TimeProvider clock)
{
    internal static readonly TimeSpan IssuedTokenLifetime = TimeSpan.FromDays(365);

    public Subject? Authenticate(string credential)
    {
        var separator = credential.IndexOf('.');
        if (separator <= 0 || !IsCredential(credential.AsSpan(separator + 1))) return null;
        return credential[..separator] switch
        {
            "user" => store.FindActiveSession(Hash(credential[(separator + 1)..]), clock.GetUtcNow()),
            "session" => store.FindActiveSession(Hash(credential), clock.GetUtcNow()),
            _ => null
        };
    }

    internal (string Token, DateTimeOffset ExpiresAt) Issue(Subject subject, SessionMethod method, TimeSpan lifetime)
    {
        var secret = NewCredential();
        var issued = method == SessionMethod.Issued;
        var token = (issued ? "user." : "session.") + secret;
        var expiresAt = clock.GetUtcNow().Add(lifetime);
        store.AddSession(subject, Hash(issued ? secret : token), method, expiresAt);
        return (token, expiresAt);
    }

    internal void RevokeIssuedToken(Subject subject) => store.RevokeIssuedToken(subject, clock.GetUtcNow());
    internal void RevokeAll(Subject subject) => store.RevokeSessions(subject, clock.GetUtcNow());

    internal static string NewCredential() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    internal static string Hash(string credential) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credential)));

    internal static bool IsCredential(ReadOnlySpan<char> value) =>
        value.Length == 64 && !value.ContainsAnyExcept("0123456789abcdef");
}
