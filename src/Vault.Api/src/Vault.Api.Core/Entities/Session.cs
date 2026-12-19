namespace Vault.Api.Core.Entities;

public enum SessionMethod { Legacy = 0, Issued = 1, AppRole = 2, Userpass = 3 }

public sealed record ActiveSecretId(Guid Accessor, DateTimeOffset ExpiresAt, int RemainingUses);

public sealed record VerifiedLogin(Subject Subject, SessionMethod Method, TimeSpan Lifetime);
