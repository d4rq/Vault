namespace Vault.Api.Contracts.Responses.Access;

public sealed record GetCapabilitiesResponse(bool Administrator, bool AuditRead,
    IReadOnlyList<string> Capabilities, bool CreateBelow);
