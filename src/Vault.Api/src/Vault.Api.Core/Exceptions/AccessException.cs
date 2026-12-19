namespace Vault.Api.Core.Exceptions;

public enum AccessError { Invalid, Missing, Conflict, Unauthorized, Forbidden }

public sealed class AccessException(AccessError error, string message, string? problem = null) : Exception(message)
{
    public string? Problem { get; } = problem;
    public AccessError Error { get; } = error;
}
