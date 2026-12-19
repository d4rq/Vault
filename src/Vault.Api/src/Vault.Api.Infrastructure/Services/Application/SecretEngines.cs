using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Exceptions;

namespace Vault.Api.Infrastructure.Services.Application;

public sealed class SecretEngines(IEnumerable<ISecretEngine> engines)
{
    private readonly Dictionary<string, ISecretEngine> _engines = engines.ToDictionary(
        x => x.Mount == "sys" ? throw new InvalidOperationException("The sys mount is reserved.") : VaultPaths.Name(x.Mount),
        StringComparer.Ordinal);
    public ISecretEngine Get(string mount) => _engines.TryGetValue(mount, out var engine) ? engine :
        throw new AccessException(AccessError.Missing, "Secret engine is not mounted.", "mount-not-found");
}
