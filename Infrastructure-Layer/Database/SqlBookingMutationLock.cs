using Application_Layer.Interfaces;

namespace Infrastructure_Layer.Database;

public sealed class SqlBookingMutationLock(IBusinessScopeAccessor scope, IPaymentReconciliationLock locks) : IBookingMutationLock
{
    public Task<IAsyncDisposable> AcquireAsync(Guid bookingId, CancellationToken cancellationToken)
    {
        if (bookingId == Guid.Empty) throw new ArgumentException("Booking ID is required.", nameof(bookingId));
        var current = scope.Current;
        return locks.AcquireAsync($"booking:{current.TenantId:D}:{current.OrganizationId:D}", bookingId.ToString("D"), cancellationToken);
    }
}
