using Application_Layer.Commands.NotificationCommands.CreateNotification;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Commands.BookingCommands.MarkBookingNoShow
{
    public class MarkBookingNoShowCommandHandler : IRequestHandler<MarkBookingNoShowCommand, OperationResult>
    {
        private readonly IBookingMutationLock _mutationLock;
        private readonly IApplicationTransactionManager _transactions;
        private readonly IBookingRepository _bookingRepository;
        private readonly IUserRepository _userRepository;
        private readonly IServiceRepository _serviceRepository;
        private readonly IStripePaymentService _stripe;
        private readonly IMediator _mediator;
        private readonly INotificationService _notificationService;
        private readonly INotificationOutboxRepository _outbox;
        private readonly INotificationRepository _notifications;
        private readonly IConfiguration _configuration;
        private readonly ILogger<MarkBookingNoShowCommandHandler> _logger;
        private readonly IBookingAuthorizationService _authorization;
        private readonly IAuditEventWriter _audit;
        private readonly IMerchantPaymentContext _merchant;
        private readonly IPaymentCustomerRepository _paymentCustomers;

        public MarkBookingNoShowCommandHandler(
            IBookingRepository bookingRepository,
            IUserRepository userRepository,
            IServiceRepository serviceRepository,
            IStripePaymentService stripe,
            IMediator mediator,
            INotificationService notificationService,
            INotificationOutboxRepository outbox,
            IConfiguration configuration,
            ILogger<MarkBookingNoShowCommandHandler> logger,
            IBookingAuthorizationService authorization,
            IAuditEventWriter audit,
            IMerchantPaymentContext merchant,
            IPaymentCustomerRepository paymentCustomers, INotificationRepository notifications, IBookingMutationLock mutationLock, IApplicationTransactionManager transactions)
        {
            _mutationLock = mutationLock; _transactions = transactions;
            _bookingRepository = bookingRepository;
            _userRepository = userRepository;
            _serviceRepository = serviceRepository;
            _stripe = stripe;
            _mediator = mediator;
            _notificationService = notificationService;
            _outbox = outbox;
            _notifications = notifications;
            _configuration = configuration;
            _logger = logger;
            _authorization = authorization;
            _audit = audit;
            _merchant = merchant;
            _paymentCustomers = paymentCustomers;
        }

        public async Task<OperationResult> Handle(MarkBookingNoShowCommand request, CancellationToken cancellationToken)
        {
            try
            {
                _authorization.EnsureCanManageBookings();
            }
            catch (BusinessAccessDeniedException)
            {
                await _audit.AppendBestEffortAsync(new AuditEventDraft(
                    AuditActions.BookingMarkedNoShow,
                    AuditTargetTypes.Booking,
                    request.BookingId.ToString(),
                    AuditOutcome.Denied,
                    IncludeLocation: true), cancellationToken);
                throw;
            }

            // A shared mutation lock protects the fresh lifecycle read and fee decision.
            BookingModel? booking;
            string title;
            string message;
            {
                await using var bookingLease = await _mutationLock.AcquireAsync(request.BookingId, cancellationToken);
                await using var transaction = await _transactions.BeginAsync(ApplicationTransactionIsolation.Serializable, cancellationToken);
                booking = await _bookingRepository.GetByIdAsync(request.BookingId);
                if (booking == null)
                {
                    return OperationResult.Failure(
                        $"Booking with ID {request.BookingId} was not found or is not active.",
                        OperationFailureType.NotFound);
                }
                if (booking.Status != BookingStatus.Active)
                    return OperationResult.Failure("Bokningen kan inte ändras i sitt nuvarande läge.", OperationFailureType.Conflict);



                if (booking.StartTime > SwedishTime.Now)
                {
                    return OperationResult.Failure("Kan inte markera en framtida bokning som utebliven.");
                }

                // Förbetald bokning (hela beloppet online): pengarna finns redan → ingen
                // kortdebitering, bara markera utebliven (det inbetalda behålls som straff).
                var prepaid = booking.PaymentStatus == PaymentStatus.PaidInFull;

                long? chargedAmountMinor = null;
                string? chargedCurrency = null;

                // Debitera no-show-avgift när Stripe är konfigurerat och bokningen INTE är förbetald.
                // Måste lyckas innan bokningen markeras — annars stannar den kvar så personalen kan försöka igen.
                if (_stripe.IsConfigured && !prepaid &&
                    !string.IsNullOrWhiteSpace(booking.StripePaymentMethodId))
                {
                    // ADR 0005: avgiften dras på klinikens anslutna konto, och kortet
                    // ligger på klinikens egen customer — inte på en global.
                    var connectedAccount = await _merchant.RequireConnectedAccountAsync();
                    if (!connectedAccount.Successful)
                    {
                        return OperationResult.Failure(
                            connectedAccount.Error!, connectedAccount.FailureType!.Value);
                    }

                    var paymentCustomer = string.IsNullOrWhiteSpace(booking.UserId)
                        ? null
                        : await _paymentCustomers.GetForUserAsync(booking.UserId);
                    if (paymentCustomer == null || string.IsNullOrWhiteSpace(booking.StripePaymentMethodId))
                    {
                        return OperationResult.Failure(
                            "Bokningen saknar sparat kort och kan inte debiteras automatiskt.");
                    }

                    var feeKr = _configuration.GetValue<decimal>("Stripe:NoShowFeeAmount", 200m);
                    var currency = _configuration["Stripe:Currency"] ?? "sek";
                    var amountMinor = PaymentAmounts.ToMinorUnit(feeKr);

                    var chargeKey = PaymentIdempotency.Key(connectedAccount.Data!, $"noshow-{booking.Id}");
                    var charge = await _stripe.ChargeOffSessionAsync(
                        connectedAccount.Data!, paymentCustomer.StripeCustomerId,
                        booking.StripePaymentMethodId, amountMinor, currency,
                        $"No-show fee for booking {booking.Id}",
                        new Dictionary<string, string>
                        {
                            ["purpose"] = NoShowFeePayment.Purpose,
                            ["bookingId"] = booking.Id.ToString(),
                            ["tenantId"] = booking.TenantId.ToString(),
                            ["organizationId"] = booking.OrganizationId.ToString(),
                            ["locationId"] = booking.LocationId.ToString()
                        },
                        chargeKey,
                        cancellationToken);

                    if (!charge.Succeeded)
                    {
                        _logger.LogWarning("No-show charge failed for booking {BookingId}: {Error}",
                            booking.Id, charge.Error);
                        return OperationResult.Failure(charge.Error ?? "No-show-avgiften kunde inte dras.");
                    }

                    // A retry may receive the original idempotent charge response
                    // after recovery already refunded it. Never record that as paid.
                    var verified = string.IsNullOrWhiteSpace(charge.PaymentIntentId) ? null :
                        await _stripe.GetPaymentIntentAsync(connectedAccount.Data!, charge.PaymentIntentId, cancellationToken);
                    if (verified is null || verified.Status != "succeeded")
                        return OperationResult.Failure("Avgiften kunde inte verifieras. Försök igen senare.", OperationFailureType.ExternalDependency);
                    if (verified.Refunded)
                        return OperationResult.Failure("Avgiften har återbetalats. Kontakta ansvarig för manuell hantering.", OperationFailureType.Conflict);

                    booking.NoShowFeeChargedAt = SwedishTime.Now;
                    chargedAmountMinor = amountMinor;
                    chargedCurrency = currency;
                }

                booking.Status = BookingStatus.NoShow;
                var feeCharged = booking.NoShowFeeChargedAt.HasValue;
                _audit.StageMandatory(new AuditEventDraft(
                    AuditActions.BookingMarkedNoShow,
                    AuditTargetTypes.Booking,
                    booking.Id.ToString(),
                    AuditOutcome.Success,
                    AuditMetadata.NoShow(
                        feeCharged,
                        chargedAmountMinor,
                        chargedCurrency,
                        feeCharged ? $"noshow-{booking.Id}" : null),
                    IncludeLocation: true));

                var service = await _serviceRepository.GetServiceByIdAsync(booking.ServiceId);
                var serviceName = service?.Name ?? "din behandling";
                title = "Utebliven bokning";
                message = booking.NoShowFeeChargedAt.HasValue
                    ? $"Du uteblev från din bokning för {serviceName} ({booking.StartTime:yyyy-MM-dd HH:mm}). En avgift har dragits från ditt sparade kort."
                    : $"Din bokning för {serviceName} ({booking.StartTime:yyyy-MM-dd HH:mm}) har markerats som utebliven.";

                CriticalNotificationQueue.Stage(_notifications, _outbox, booking, title, message,
                    NotificationType.NoShowFeeCharged, DateTime.UtcNow);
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
                        NotificationType.NoShowFeeCharged,
                        booking.Id,
                        NotificationDeliveryScope.FromBooking(booking));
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
