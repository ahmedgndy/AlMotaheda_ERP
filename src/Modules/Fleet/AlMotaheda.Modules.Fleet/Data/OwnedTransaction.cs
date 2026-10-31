using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace AlMotaheda.Modules.Fleet.Data;

/// <summary>
/// A transaction a slice begins only when none is open. The direct actions (assign, rent, register) run in their
/// own transaction; approving an equipment request runs the same code inside the request's transaction, so the
/// request and what it creates are saved together or not at all. When the transaction is not owned, commit and
/// rollback are left to its owner.
/// </summary>
internal sealed class OwnedTransaction : IAsyncDisposable
{
    private readonly IDbContextTransaction? _owned;

    private OwnedTransaction(IDbContextTransaction? owned) => _owned = owned;

    /// <summary>True when this slice began the transaction (it was not called inside another one).</summary>
    public bool Owns => _owned is not null;

    public static async Task<OwnedTransaction> BeginAsync(DbContext db, CancellationToken cancellationToken) =>
        new(db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null);

    public Task CommitAsync(CancellationToken cancellationToken) => _owned?.CommitAsync(cancellationToken) ?? Task.CompletedTask;

    public Task RollbackAsync(CancellationToken cancellationToken) => _owned?.RollbackAsync(cancellationToken) ?? Task.CompletedTask;

    public ValueTask DisposeAsync() => _owned?.DisposeAsync() ?? ValueTask.CompletedTask;
}
