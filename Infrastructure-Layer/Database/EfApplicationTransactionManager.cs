using System.Data;
using Application_Layer.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Infrastructure_Layer.Database;

internal sealed class EfApplicationTransactionManager : IApplicationTransactionManager
{
    private readonly ElsaBeautyDbContext _context;

    public EfApplicationTransactionManager(ElsaBeautyDbContext context)
    {
        _context = context;
    }

    public async Task<IApplicationTransaction> BeginAsync(
        ApplicationTransactionIsolation isolation = ApplicationTransactionIsolation.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        if (_context.Database.CurrentTransaction != null)
        {
            throw new InvalidOperationException("An application transaction is already active in this scope.");
        }

        var databaseIsolation = isolation switch
        {
            ApplicationTransactionIsolation.ReadCommitted => IsolationLevel.ReadCommitted,
            ApplicationTransactionIsolation.Serializable => IsolationLevel.Serializable,
            _ => throw new ArgumentOutOfRangeException(nameof(isolation), isolation, null)
        };

        var transaction = await _context.Database.BeginTransactionAsync(
            databaseIsolation, cancellationToken);
        return new EfApplicationTransaction(transaction);
    }

    private sealed class EfApplicationTransaction : IApplicationTransaction
    {
        private readonly IDbContextTransaction _transaction;
        private bool _completed;

        public EfApplicationTransaction(IDbContextTransaction transaction)
        {
            _transaction = transaction;
        }

        public async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            await _transaction.CommitAsync(cancellationToken);
            _completed = true;
        }

        public async Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            if (_completed)
            {
                return;
            }

            await _transaction.RollbackAsync(cancellationToken);
            _completed = true;
        }

        public async ValueTask DisposeAsync()
        {
            if (!_completed)
            {
                await _transaction.RollbackAsync();
            }

            await _transaction.DisposeAsync();
        }
    }
}
