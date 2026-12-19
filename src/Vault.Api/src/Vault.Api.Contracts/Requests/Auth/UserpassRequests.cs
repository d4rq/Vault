namespace Vault.Api.Contracts.Requests.Auth;

public sealed class PutUserpassPasswordRequest
{
    public required string Password { get; init; }
}

public sealed class PostUserpassLoginRequest
{
    public required string Username { get; init; }
    public required string Password { get; init; }
}
