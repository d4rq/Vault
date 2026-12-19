using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vault.Api.Contracts.Responses.Secrets;

public sealed record GetSecretResponse(JsonElement Data,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    SecretVersionResponse? Metadata = null);
public sealed record SecretVersionResponse(long Version, DateTimeOffset? CreatedAt, DateTimeOffset? DeletedAt, DateTimeOffset? DestroyedAt);
public sealed record GetSecretHistoryResponse(IReadOnlyList<SecretVersionResponse> Versions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? NextBefore = null);
public sealed record ListSecretsResponse(IReadOnlyList<string> Keys);
