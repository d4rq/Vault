namespace Vault.Api.Contracts.Responses.Auth;

public sealed record PostUserpassLoginResponse(string Token, DateTimeOffset ExpiresAt);
