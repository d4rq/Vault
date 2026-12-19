namespace Vault.Sdk;

public sealed record Session(string Token, DateTimeOffset ExpiresAt)
{
    public override string ToString() => $"Session expires {ExpiresAt:O}";
}

public sealed record UserToken(string Name, string Token)
{
    public override string ToString() => Name;
}

public sealed record AppRole(string Name, string RoleId, bool Enabled, int TokenTtlSeconds)
{
    public override string ToString() => Name;
}

public sealed record AppRoleDetails(string Name, string RoleId, bool Enabled, int TokenTtlSeconds,
    IReadOnlyList<string> Roles, IReadOnlyList<SecretIdInfo> SecretIds)
{
    public override string ToString() => Name;
}

public sealed record SecretIdInfo(Guid Accessor, DateTimeOffset ExpiresAt, int RemainingUses);
public sealed record IssuedSecretId(string SecretId, Guid Accessor, DateTimeOffset ExpiresAt)
{
    public override string ToString() => Accessor.ToString();
}

public sealed record Secret<T>(T Data, SecretVersion? Metadata)
{
    public override string ToString() => $"Secret (version {Metadata?.Version})";
}

public sealed record SecretVersion(long Version, DateTimeOffset? CreatedAt, DateTimeOffset? DeletedAt, DateTimeOffset? DestroyedAt);
public sealed record SecretHistory(IReadOnlyList<SecretVersion> Versions, string? NextBefore);
internal sealed record KeysResponse(IReadOnlyList<string> Keys);
internal sealed record NamesResponse(IReadOnlyList<string> Names);

public sealed record User(string Name, bool Enabled, bool Administrator, bool HasToken, bool HasPassword,
    IReadOnlyDictionary<string, string> Metadata, IReadOnlyList<string> Roles, IReadOnlyList<AccessGrant> Grants);
public sealed record AccessGrant(string Role, string Policy, string Path, IReadOnlyList<string> Capabilities);
public sealed record Role(string Name, string Description, IReadOnlyList<string> Policies, IReadOnlyList<Subject> Subjects);
public sealed record Subject(string Type, string Name);
public sealed record Policy(string Name, IReadOnlyList<PolicyRule> Rules, IReadOnlyList<string> Roles);
public sealed record PolicyRule(string Path, IReadOnlyList<string> Capabilities);
public sealed record AccessRights(bool Administrator, bool AuditRead, IReadOnlyList<string> Capabilities, bool CreateBelow);

public sealed record AuditPage(IReadOnlyList<AuditEvent> Events, string? NextBefore, string? Through);
public sealed record AuditEvent(DateTimeOffset Time, string? SubjectType, string? SubjectName, string Method,
    string Path, int StatusCode, string RequestId);

public sealed record SealStatus(bool Initialized, bool Sealed, int Shares, int Threshold, int Progress);
public sealed record Initialization(IReadOnlyList<string> UnsealShares);
public sealed record ShareRecipient(Guid Id, string PublicKey, string RetrievalToken)
{
    public override string ToString() => Id.ToString();
}
public sealed record SharePackage(string Algorithm, byte[] Ciphertext);
public sealed record Liveness(bool Live);
public sealed record Readiness(bool Ready);
