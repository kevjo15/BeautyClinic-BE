namespace Application_Layer.Interfaces;

/// <summary>Serializes lifecycle decisions before reading or charging an existing booking.</summary>
public interface IBookingMutationLock
{
    Task<IAsyncDisposable> AcquireAsync(Guid bookingId, CancellationToken cancellationToken);
}
