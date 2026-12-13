using MediatR;
using Microsoft.Extensions.Logging;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Application_Layer.Commands.NotificationCommands.CreateNotification;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;

namespace Application_Layer.Commands.BookingCommands.CancelBooking
{
    public class CancelBookingCommandHandler : IRequestHandler<CancelBookingCommand, OperationResult>
    {
        private readonly IBookingMutationLock _mutationLock;
        private readonly IApplicationTransactionManager _transactions;
        private readonly IBookingRepository _bookingRepository;
        private readonly IServiceRepository _serviceRepository;
        private readonly IMediator _mediator;
        private readonly INotificationService _notificationService;
        private readonly INotificationOutboxRepository _outbox;
        private readonly INotificationRepository _notifications;
        private readonly ILogger<CancelBookingCommandHandler> _logger;
        private readonly IStripePaymentService _stripe;
        private readonly IBookingAuthorizationService _authorization;
        private readonly IAuditEventWriter _audit;
        private readonly ICustomerRecordRepository _customerRecords;
        private readonly IMerchantPaymentContext _merchant;

        public CancelBookingCommandHandler(
            IBookingRepository bookingRepository,
            IServiceRepository serviceRepository,
            IMediator mediator,
            INotificationService notificationService,
            INotificationOutboxRepository outbox,
            ILogger<CancelBookingCommandHandler> logger,
            IStripePaymentService stripe,
            IBookingAuthorizationService authorization,
            IAuditEventWriter audit,
            ICustomerRecordRepository customerRecords,
            IMerchantPaymentContext merchant, INotificationRepository notifications, IBookingMutationLock mutationLock, IApplicationTransactionManager transactions)
        {
            _mutationLock = mutationLock; _transactions = transactions;
            _bookingRepository = bookingRepository;
            _serviceRepository = serviceRepository;
            _mediator = mediator;
            _notificationService = notificationService;
            _outbox = outbox;
            _notifications = notifications;
            _logger = logger;
            _stripe = stripe;
            _authorization = authorization;
            _audit = audit;
            _customerRecords = customerRecords;
            _merchant = merchant;
        }

        public async Task<OperationResult> Handle(CancelBookingCommand request, CancellationToken cancellationToken)
        {
            var booking = await _bookingRepository.GetByIdAsync(request.Id);
            if (booking == null)
            {
                return OperationResult.Failure(
                    $"Booking with ID {request.Id} was not found.",
                    OperationFailureType.NotFound);
            }

            if (!await BookingOwnership.IsOwnedByAsync(booking, request.RequestingUserId, _customerRecords))
            {
                if (request.CanManageBooking)
                {
                    try
                    {
                        _authorization.EnsureCanManageBookings();
                    }
                    catch (BusinessAccessDeniedException)
                    {
                        await _audit.AppendBestEffortAsync(new AuditEventDraft(
                            AuditActions.BookingCancelled,
                            AuditTargetTypes.Booking,
                            booking.Id.ToString(),
                            AuditOutcome.Denied,
                            IncludeLocation: true), cancellationToken);
                        throw;
                    }
                }
                else
                {
                    return OperationResult.Failure(
                        $"Booking with ID {request.Id} was not found.",
                        OperationFailureType.NotFound);
                }
            }


            string title;
            string message;
            {
                await using var bookingLease = await _mutationLock.AcquireAsync(request.Id, cancellationToken);
                await using var transaction = await _transactions.BeginAsync(ApplicationTransactionIsolation.Serializable, cancellationToken);
                booking = await _bookingRepository.GetByIdAsync(request.Id);
                if (booking is null) return OperationResult.Failure("Bokningen kunde inte hittas.", OperationFailureType.NotFound);

                if (booking.Status != BookingStatus.Active)
                    return OperationResult.Failure("Bokningen kan inte ändras i sitt nuvarande läge.", OperationFailureType.Conflict);

                if (booking.StartTime <= SwedishTime.Now)
                {
                    return OperationResult.Failure("Cannot cancel a booking that has already started or completed.");
                }

                // Återbetalning: om kunden betalat online återbetalas hela beloppet vid
                // avbokning i god tid (>24h före). Senare än så behålls pengarna som
                // sen-avboknings-avgift (samma gräns som no-show, enligt villkoren).
                var refunded = false;
                var paidOnline = !string.IsNullOrWhiteSpace(booking.StripePaymentIntentId)
                    && booking.PaymentStatus == PaymentStatus.PaidInFull;
                if (_stripe.IsConfigured && paidOnline)
                {
                    var hoursUntilStart = (booking.StartTime - SwedishTime.Now).TotalHours;
                    if (hoursUntilStart > 24)
                    {
                        // ADR 0005: återbetalningen sker på klinikens anslutna konto.
                        var connectedAccount = await _merchant.RequireConnectedAccountAsync();
                        if (!connectedAccount.Successful)
                        {
                            return OperationResult.Failure(
                                connectedAccount.Error!, connectedAccount.FailureType!.Value);
                        }

                        var refundKey = PaymentIdempotency.Key(
                            connectedAccount.Data!, $"refund-{booking.Id}");
                        var refund = await _stripe.RefundAsync(
                            connectedAccount.Data!, booking.StripePaymentIntentId!,
                            amountMinorUnit: null, refundKey, cancellationToken);
                        if (!refund.Succeeded)
                        {
                            // Blockera avbokningen om återbetalningen inte gick — undvik att
                            // bokningen försvinner medan kundens pengar är kvar. Låt kunden försöka igen.
                            return OperationResult.Failure(refund.Error ?? "Återbetalningen misslyckades. Försök igen.");
                        }
                        booking.PaymentStatus = PaymentStatus.Refunded;
                        refunded = true;
                    }
                }

                // Soft delete: behåll bokningen men markera den som avbokad, så att
                // avbokningen kan följas upp i adminrapporten. Operativa queries
                // (mina bokningar, personalens schema, konfliktkontroll) filtrerar
                // bort avbokade rader så tiden frigörs precis som vid hård radering.
                booking.Status = BookingStatus.Cancelled;
                _audit.StageMandatory(new AuditEventDraft(
                    AuditActions.BookingCancelled,
                    AuditTargetTypes.Booking,
                    booking.Id.ToString(),
                    AuditOutcome.Success,
                    AuditMetadata.Cancellation(refunded, paidOnline, refunded ? $"refund-{booking.Id}" : null),
                    IncludeLocation: true));

                var service = await _serviceRepository.GetServiceByIdAsync(booking.ServiceId);
                var serviceName = service != null ? service.Name : "tjänsten";

                title = "Bokning avbokad";
                var refundNote = refunded
                    ? " Ditt inbetalda belopp återbetalas."
                    : paidOnline ? " Enligt villkoren återbetalas inte beloppet vid avbokning senare än 24 timmar före besöket." : "";
                message = $"Din bokning för {serviceName} " +
                              $"({booking.StartTime:yyyy-MM-dd HH:mm}) har avbokats.{refundNote}";

                CriticalNotificationQueue.Stage(_notifications, _outbox, booking, title, message,
                    NotificationType.BookingCancellation, DateTime.UtcNow);
                await _bookingRepository.UpdateAsync(booking);
                await transaction.CommitAsync(cancellationToken);
            } // Release the SQL transaction and booking lock before delivery can wait.


            if (!string.IsNullOrWhiteSpace(booking.UserId))
            {
                try
                {
                    await _notificationService.SendBookingNotificationAsync(
                        booking.UserId,
                        title,
                        message,
                        NotificationType.BookingCancellation,
                        booking.Id,
                        NotificationDeliveryScope.FromBooking(booking)
                    );
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(exception, "Fast notification delivery failed for booking {BookingId}; durable delivery remains queued", booking.Id);
                }
            }

            return OperationResult.Success();
        }
    }
}
