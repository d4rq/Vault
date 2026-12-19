using Vault.Api.Core.Abstractions;
using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;

namespace Vault.Api.Infrastructure.Services.Application;

// Coordinates mutations and sealing within the single Vault process.
public sealed class VaultMutationGate;
public sealed class AuditCommitException(Exception cause) : Exception("Vault mutation could not be committed.", cause);

public sealed class VaultMutations(IVaultUnitOfWork work, IRequestJournal journal, VaultMutationGate gate,
    VaultAuthorization authorization, IVaultBarrier barrier, AccessService access, AppRoleService appRole,
    IAccessStore accessStore, SessionService sessions, AdminBootstrap bootstrap, TimeProvider clock)
{
    public bool Committed { get; private set; }
    public bool Sealed { get; private set; }

    private T Execute<T>(VaultOperation operation, int status, Func<Subject?, T> mutate, Func<T, Subject>? auditSubject = null)
    {
        // Waiting for SQLite's writer reservation must leave the seal gate available.
        var transaction = work.BeginWrite();
        lock (gate)
        {
            using (transaction)
            {
                var actor = authorization.Authenticate(operation);
                authorization.Authorize(operation, actor);
                var result = mutate(actor);
                if (auditSubject is not null) actor = auditSubject(result);
                try
                {
                    journal.Stage(new(clock.GetUtcNow(), actor?.Type, actor?.Name, operation.Method, operation.Path,
                        status, operation.RequestId));
                    work.Commit();
                    Committed = true;
                }
                catch (Exception exception)
                {
                    throw new AuditCommitException(exception);
                }
                return result;
            }
        }
    }

    private void Execute(VaultOperation operation, int status, Action<Subject?> mutate) =>
        Execute(operation, status, actor => { mutate(actor); return true; });

    public string BootstrapAdministrator(VaultOperation operation, string? token)
    {
        RequireUninitializedAdministrator();
        if (!bootstrap.Matches(token ?? ""))
            throw new AccessException(AccessError.Forbidden, "Invalid admin bootstrap token.", "invalid-admin-bootstrap");
        return Execute(operation with { Mode = VaultAccessMode.Bootstrap }, 201, _ =>
        {
            RequireUninitializedAdministrator();
            return access.AddUser("admin", administrator: true);
        }, _ => new Subject("user", "admin"));
    }

    private void RequireUninitializedAdministrator()
    {
        if (accessStore.HasAdministrator())
            throw new AccessException(AccessError.Conflict, "Administrator already exists.", "administrator-exists");
    }

    internal void ChangePassword(VaultOperation operation, Action change) =>
        Execute(Administrator(operation), 204, _ => change());

    public string AddUser(VaultOperation operation, string name) =>
        Execute(Administrator(operation), 201, _ => access.AddUser(name));

    public void UpdateUser(VaultOperation operation, string name, bool? enabled, IReadOnlyDictionary<string, string>? metadata) =>
        Execute(Administrator(operation), 204, _ => access.UpdateUser(name, enabled, metadata));

    public void DeleteUser(VaultOperation operation, string name) =>
        Execute(Administrator(operation), 204, _ => access.DeleteUser(name));

    public void RevokeUserToken(VaultOperation operation, string name) =>
        Execute(Administrator(operation), 204, _ => access.RevokeUserToken(name));

    public void AddRole(VaultOperation operation, string role) =>
        Execute(Administrator(operation), 201, _ => access.AddRole(role));

    public void UpdateRole(VaultOperation operation, string role, string description) =>
        Execute(Administrator(operation), 204, _ => access.UpdateRole(role, description));

    public void DeleteRole(VaultOperation operation, string role) =>
        Execute(Administrator(operation), 204, _ => access.DeleteRole(role));

    public void PutPolicy(VaultOperation operation, string name, PolicyRule[] rules) =>
        Execute(Administrator(operation), 204, _ => access.PutPolicy(name, rules));

    public void DeletePolicy(VaultOperation operation, string name) =>
        Execute(Administrator(operation), 204, _ => access.DeletePolicy(name));

    public void SetRolePolicy(VaultOperation operation, string role, string policy, bool bound) =>
        Execute(Administrator(operation), 204, _ => access.SetRolePolicy(role, policy, bound));

    public void SetSubjectRole(VaultOperation operation, string type, string name, string role, bool bound) =>
        Execute(Administrator(operation), 204, _ => access.SetSubjectRole(type, name, role, bound));

    public (string RoleId, bool Enabled, int TokenTtlSeconds) CreateAppRole(VaultOperation operation, string name, int ttl) =>
        Execute(Administrator(operation), 201, _ => appRole.Create(name, ttl));

    public void SetAppRoleEnabled(VaultOperation operation, string name, bool enabled) =>
        Execute(Administrator(operation), 204, _ => appRole.SetEnabled(name, enabled));

    public (string SecretId, Guid Accessor, DateTimeOffset ExpiresAt) IssueSecretId(
        VaultOperation operation, string name, int ttl, int maxUses) =>
        Execute(Administrator(operation), 201, _ => appRole.IssueSecretId(name, ttl, maxUses));

    public void RevokeSecretId(VaultOperation operation, string name, Guid accessor) =>
        Execute(Administrator(operation), 204, _ => appRole.RevokeSecretId(name, accessor));

    public T ExecuteSecret<T>(VaultOperation operation, int status, string path, Capability capability, Func<T> mutate)
    {
        var mode = operation.Mode == VaultAccessMode.Administrator ? VaultAccessMode.Administrator : VaultAccessMode.Authenticated;
        return Execute(operation with { Mode = mode }, status, actor =>
        {
            if (!access.Allows(actor!, path, capability))
                throw new AccessException(AccessError.Forbidden, "Capability is not granted for this path.");
            return mutate();
        });
    }

    public void ExecuteSecret(VaultOperation operation, string path, Capability capability, Action mutate) =>
        ExecuteSecret(operation, 204, path, capability, () => { mutate(); return true; });

    private static VaultOperation Administrator(VaultOperation operation) => operation with { Mode = VaultAccessMode.Administrator };

    public string RotateUserToken(VaultOperation operation, string name) =>
        Execute(Administrator(operation), 200, _ => access.RotateUserToken(name));

    public string RecoverAdministrator(VaultOperation operation, IReadOnlyList<string> shares)
    {
        // The recovery shares are fixed at initialization. Validate before reserving SQLite's writer
        // and recheck the sealed state under the gate when executing the recovery.
        barrier.VerifyRecoveryQuorum(shares);
        return Execute(operation with { Mode = VaultAccessMode.Quorum }, 200, _ => access.RotateUserToken("admin"));
    }

    public (Subject Subject, string Token, DateTimeOffset ExpiresAt) Login(VaultOperation operation, string roleId, string secretId) =>
        Login(operation, () => appRole.Verify(roleId, secretId));

    // Verify inside the transaction so consuming one-time credentials rolls back with the session and audit.
    public (Subject Subject, string Token, DateTimeOffset ExpiresAt) Login(VaultOperation operation, Func<VerifiedLogin> verify) =>
        Execute(operation with { Mode = VaultAccessMode.Login }, 200, _ =>
        {
            var login = verify();
            if (login.Method is SessionMethod.Issued or SessionMethod.Legacy || !Enum.IsDefined(login.Method) ||
                login.Lifetime <= TimeSpan.Zero)
                throw new InvalidOperationException("Invalid login session parameters.");
            if (!accessStore.IsEnabled(login.Subject))
                throw new AccessException(AccessError.Unauthorized, "Invalid credentials.", "invalid-credentials");
            var issued = sessions.Issue(login.Subject, login.Method, login.Lifetime);
            return (login.Subject, issued.Token, issued.ExpiresAt);
        }, issued => issued.Subject);

    public void Seal(VaultOperation operation)
    {
        operation = Administrator(operation);
        lock (gate)
        {
            using (work.BeginRead())
                authorization.Authorize(operation, authorization.Authenticate(operation));
            barrier.Seal();
            Sealed = true;
        }
    }
}
