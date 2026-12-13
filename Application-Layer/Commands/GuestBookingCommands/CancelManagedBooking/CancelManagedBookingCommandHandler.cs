using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.GuestBookingCommands.CancelManagedBooking;

public sealed class CancelManagedBookingCommandHandler
    : IRequestHandler<CancelManagedBookingCommand, OperationResult>
{
    private readonly IBookingMutationLock _mutationLock;
    private readonly IApplicationTransactionManager _transactions;
    private readonly IBookingManagementGrantRepository _grants;
    private readonly IBookingRepository _bookings;
    private readonly IGuestSecretProtector _secrets;
    private readonly IAuditEventWriter _audit;

    public CancelManagedBookingCommandHandler(
        IBookingManagementGrantRepository grants,
        IBookingRepository bookings,
        IGuestSecretProtector secrets,
        IAuditEventWriter audit, IBookingMutationLock mutationLock, IApplicationTransactionManager transactions)
    {
        _mutationLock = mutationLock; _transactions = transactions;
        _grants = grants;
        _bookings = bookings;
        _secrets = secrets;
        _audit = audit;
    }

    public async Task<OperationResult> Handle(
        CancelManagedBookingCommand request,
        CancellationToken cancellationToken)
    {
        var access = await GuestBookingAccess.ResolveAsync(
            request.Token, _grants, _secrets, _audit, cancellationToken);
        if (access is null)
        {
            return OperationResult.Failure(
                GuestBookingAccess.DeniedMessage, OperationFailureType.NotFound);
        }

        await using var bookingLease = await _mutationLock.AcquireAsync(access.Value.Booking.Id, cancellationToken);
        await using var transaction = await _transactions.BeginAsync(ApplicationTransactionIsolation.Serializable, cancellationToken);
        access = await GuestBookingAccess.ResolveAsync(request.Token, _grants, _secrets, _audit, cancellationToken);
        if (access is null)
            return OperationResult.Failure(GuestBookingAccess.DeniedMessage, OperationFailureType.NotFound);

        var booking = access.Value.Booking;
        if (booking.Status == BookingStatus.Cancelled)
        {
            // Redan avbokad — svara som lyckat så att ett omförsök inte ser ut
            // som ett fel för kunden.
            return OperationResult.Success();
        }

        if (!GuestBookingProjection.CanCancel(booking))
        {
            return OperationResult.Failure(
                "Den här tiden går inte längre att avboka. Kontakta kliniken.",
                OperationFailureType.Validation);
        }

        // Gästbokningar skapas utan onlinebetalning i denna version. Skulle en
        // betald bokning ändå nå hit ska pengarna hanteras av kliniken, inte
        // tyst hoppas över.
        if (booking.PaymentStatus == PaymentStatus.PaidInFull)
        {
            return OperationResult.Failure(
                "Kontakta kliniken för att avboka den här tiden.",
                OperationFailureType.Validation);
        }

        booking.Status = BookingStatus.Cancelled;
        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.BookingCancelled,
            AuditTargetTypes.Booking,
            booking.Id.ToString(),
            AuditOutcome.Success,
            AuditMetadata.Cancellation(refunded: false, paidOnline: false, refundIdempotencyKey: null),
            IncludeLocation: true));
        await _bookings.UpdateAsync(booking);
        await transaction.CommitAsync(cancellationToken);

        return OperationResult.Success();
    }
}
