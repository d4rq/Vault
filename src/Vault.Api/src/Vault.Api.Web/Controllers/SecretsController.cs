using Microsoft.AspNetCore.Mvc;
using Vault.Api.Contracts.Requests.Secrets;
using Vault.Api.Contracts.Responses.Secrets;
using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;
using Vault.Api.Infrastructure.Services;
using Vault.Api.Infrastructure.Services.Application;

namespace Vault.Api.Web.Controllers;

[ApiController]
[VaultAccess(VaultAccessMode.Authenticated)]
[Route("v1/secrets/{mount}/{**path}")]
public sealed class SecretsController(SecretEngines engines, AccessService access, VaultMutations mutations, VaultRequest vault) : ControllerBase
{
    [HttpGet]
    public IActionResult GetSecret(string mount, string? path, [FromQuery] long? version = null,
        [FromQuery] bool list = false, [FromQuery] bool browse = false) =>
        browse ? Browse(mount, path) : list ? ListSecrets(mount, path) : Operate(mount, path, Capability.Read, (engine, key) =>
        {
            if (engine is IVersionedSecretEngine versioned)
            {
                var result = versioned.ReadVersion(key, version);
                return Ok(new GetSecretResponse(result.Data, Describe(result.Metadata)));
            }
            if (version.HasValue) throw VersioningUnsupported();
            return Ok(new GetSecretResponse(engine.Read(key)));
        });

    [AcceptVerbs("LIST")]
    public IActionResult ListSecrets(string mount, string? path) => Operate(mount, path, Capability.List,
        (engine, key) => Ok(new ListSecretsResponse(engine.List(key))));

    private IActionResult Browse(string mount, string? path)
    {
        var (key, _) = VaultPaths.ResolveSecret(mount, path, allowRoot: true);
        if (engines.Get(mount) is not IBrowsableSecretEngine browsable)
            throw new AccessException(AccessError.Invalid, "This engine does not support filtered browsing.");
        return Ok(new ListSecretsResponse(access.Browse(vault.Subject!, browsable, key)));
    }

    [HttpPost]
    [RequestSizeLimit(256 * 1024)]
    public IActionResult PostSecret(string mount, string? path, WriteSecretRequest request) =>
        Write(mount, path, request, create: true);

    [HttpPut]
    [RequestSizeLimit(256 * 1024)]
    public IActionResult PutSecret(string mount, string? path, WriteSecretRequest request) =>
        Write(mount, path, request, create: false);

    [HttpDelete]
    public IActionResult DeleteSecret(string mount, string? path, [FromQuery] long? version = null) =>
        Mutate(mount, path, Capability.Delete, (engine, key) =>
        {
            if (version is { } number) Versioned(engine).DeleteVersion(key, number);
            else engine.Delete(key);
        });

    [HttpGet("/v1/secret-versions/{mount}/{**path}")]
    public IActionResult GetHistory(string mount, string? path, [FromQuery] int? limit = null, [FromQuery] long? before = null) =>
        Operate(mount, path, Capability.Read, (engine, key) =>
        {
            if (limit is < 1 or > 500 || before is <= 0)
                throw new AccessException(AccessError.Invalid, "Expected 1 <= limit <= 500 and a positive cursor.");
            var pageSize = limit ?? (before.HasValue ? 100 : (int?)null);
            var versions = Versioned(engine).History(key, pageSize + 1, before);
            if (pageSize is { } size && versions.Count > size)
                return Ok(new GetSecretHistoryResponse(versions.Take(size).Select(Describe).ToArray(),
                    versions[size - 1].Version.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            return Ok(new GetSecretHistoryResponse(versions.Select(Describe).ToArray()));
        });

    [HttpPost("/v1/secret-versions/{mount}/{version:long}/{**path}")]
    public IActionResult UndeleteVersion(string mount, long version, string? path) => Mutate(mount, path, Capability.Update,
        (engine, key) => Versioned(engine).UndeleteVersion(key, version));

    [HttpDelete("/v1/secret-versions/{mount}/{version:long}/{**path}")]
    [VaultAccess(VaultAccessMode.Administrator)]
    public IActionResult DestroyVersion(string mount, long version, string? path) => Mutate(mount, path, Capability.Delete,
        (engine, key) => Versioned(engine).DestroyVersion(key, version));

    private IActionResult Write(string mount, string? path, WriteSecretRequest request, bool create)
    {
        var capability = create ? Capability.Create : Capability.Update;
        var (key, canonicalPath) = VaultPaths.ResolveSecret(mount, path, allowRoot: false);
        RequireCapability(vault.Subject!, canonicalPath, capability);
        var version = mutations.ExecuteSecret<long?>(vault.Operation, create ? 201 : 204, canonicalPath, capability, () =>
        {
            var engine = engines.Get(mount);
            if (engine is IVersionedSecretEngine versioned)
                return create ? versioned.CreateVersion(key, request.Data, request.Cas) :
                    versioned.UpdateVersion(key, request.Data, request.Cas);
            if (request.Cas.HasValue) throw VersioningUnsupported();
            if (create) engine.Create(key, request.Data);
            else engine.Update(key, request.Data);
            return null;
        });
        if (version is { } number)
            Response.Headers["X-Vault-Secret-Version"] = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return create ? StatusCode(201) : NoContent();
    }

    private static SecretVersionResponse Describe(SecretVersion version) =>
        new(version.Version, version.CreatedAt, version.DeletedAt, version.DestroyedAt);

    private static IVersionedSecretEngine Versioned(ISecretEngine engine) =>
        engine as IVersionedSecretEngine ?? throw VersioningUnsupported();

    private static AccessException VersioningUnsupported() => new(AccessError.Invalid, "This engine does not support versioning.");

    private IActionResult Operate(string mount, string? path, Capability capability, Func<ISecretEngine, string, IActionResult> run)
    {
        var (key, canonicalPath) = VaultPaths.ResolveSecret(mount, path, allowRoot: capability == Capability.List);
        RequireCapability(vault.Subject!, canonicalPath, capability);
        return run(engines.Get(mount), key);
    }

    private IActionResult Mutate(string mount, string? path, Capability capability, Action<ISecretEngine, string> run)
    {
        var (key, canonicalPath) = VaultPaths.ResolveSecret(mount, path, allowRoot: false);
        RequireCapability(vault.Subject!, canonicalPath, capability);
        mutations.ExecuteSecret(vault.Operation, canonicalPath, capability, () => run(engines.Get(mount), key));
        return NoContent();
    }

    private void RequireCapability(Subject subject, string path, Capability capability)
    {
        if (!access.Allows(subject, path, capability))
            throw new AccessException(AccessError.Forbidden, "Capability is not granted for this path.");
    }
}
