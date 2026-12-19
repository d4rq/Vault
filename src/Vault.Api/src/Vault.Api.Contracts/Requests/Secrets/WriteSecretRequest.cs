using System.Text.Json;

namespace Vault.Api.Contracts.Requests.Secrets;

public sealed record WriteSecretRequest(JsonElement Data, long? Cas = null);
