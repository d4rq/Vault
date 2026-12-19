using Vault.Api.Core.Entities;

namespace Vault.Api.Core.Abstractions;

public interface IRequestJournal
{
    void Stage(AuditEvent entry);
    void Append(AuditEvent entry);
    AuditPage Search(AuditQuery query);
}
