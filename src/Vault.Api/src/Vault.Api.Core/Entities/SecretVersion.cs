using System.Text.Json;

namespace Vault.Api.Core.Entities;

public sealed record SecretVersion(long Version, DateTimeOffset? CreatedAt, DateTimeOffset? DeletedAt, DateTimeOffset? DestroyedAt)
{
    public bool Available => DeletedAt is null && DestroyedAt is null;
}

public sealed record SecretVersionData(JsonElement Data, SecretVersion Metadata);
