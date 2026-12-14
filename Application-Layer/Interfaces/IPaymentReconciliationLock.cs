namespace Application_Layer.Interfaces;

public interface IPaymentReconciliationLock
{
    Task<IAsyncDisposable> AcquireAsync(string connectedAccountId, string paymentIntentId,
        CancellationToken cancellationToken);
}
