namespace Application_Layer.Interfaces;

public enum ApplicationTransactionIsolation
{
    ReadCommitted,
    Serializable
}

public interface IApplicationTransactionManager
{
    Task<IApplicationTransaction> BeginAsync(
        ApplicationTransactionIsolation isolation = ApplicationTransactionIsolation.ReadCommitted,
        CancellationToken cancellationToken = default);
}

public interface IApplicationTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken = default);
    Task RollbackAsync(CancellationToken cancellationToken = default);
}
