using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Vault.Api.Core.Abstractions;

namespace Vault.Api.Data.Sqlite;

public sealed class SqliteVaultUnitOfWork(VaultDbContext db) : IVaultUnitOfWork
{
    public IDisposable BeginRead()
    {
        db.Database.OpenConnection();
        try
        {
            var connection = (SqliteConnection)db.Database.GetDbConnection();
            var snapshot = connection.BeginTransaction(deferred: true);
            try { return new ReadSnapshot(db, db.Database.UseTransaction(snapshot)!, snapshot); }
            catch
            {
                snapshot.Dispose();
                throw;
            }
        }
        catch
        {
            db.Database.CloseConnection();
            throw;
        }
    }

    private sealed class ReadSnapshot(VaultDbContext db, IDisposable enlistment, SqliteTransaction snapshot) : IDisposable
    {
        public void Dispose()
        {
            try { using (snapshot) enlistment.Dispose(); }
            finally { db.Database.CloseConnection(); }
        }
    }

    // SQLite takes the writer reservation immediately, before authorization and CAS are rechecked.
    public IDisposable BeginWrite() => new WriteTransaction(db, db.Database.BeginTransaction());

    public void Commit()
    {
        db.SaveChanges();
        db.Database.CurrentTransaction!.Commit();
    }

    private sealed class WriteTransaction(VaultDbContext db, IDisposable transaction) : IDisposable
    {
        public void Dispose()
        {
            try { transaction.Dispose(); }
            finally { db.ChangeTracker.Clear(); }
        }
    }
}
