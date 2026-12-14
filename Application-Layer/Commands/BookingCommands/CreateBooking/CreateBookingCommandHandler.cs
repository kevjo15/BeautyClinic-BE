using System.Globalization;
using MediatR;
using Application_Layer.Mapping;
using Application_Layer.Common;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Commands.NotificationCommands.CreateNotification;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Commands.BookingCommands.CreateBooking
{
    public class CreateBookingCommandHandler : IRequestHandler<CreateBookingCommand, OperationResult<BookingModel>>
    {
        private readonly IBookingRepository _bookingRepository;
        private readonly IApplicationMapper _mapper;
        private readonly IServiceRepository _serviceRepository;
        private readonly IMediator _mediator;

        private readonly INotificationService _notificationService;
        private readonly IConversationRepository _conversationRepository;
        private readonly IUserRepository _userRepository;
        private readonly IStripePaymentService _stripePaymentService;
        private readonly ILocationStaffRepository _locationStaffRepository;
        private readonly IEmployeeServiceEligibilityRepository _eligibilityRepository;
        private readonly IWorkingTimeService _workingTime;
        private readonly IAuditEventWriter _audit;
        private readonly IMerchantPaymentContext _merchant;
        private readonly IApplicationTransactionManager _transactions;
        private readonly ILogger<CreateBookingCommandHandler> _logger;
        private readonly IBusinessScopeAccessor _scope;
        private readonly IPaymentCustomerRepository _paymentCustomers;

        public CreateBookingCommandHandler(
            IBookingRepository bookingRepository,
            IApplicationMapper mapper,
            IServiceRepository serviceRepository,
            IMediator mediator,
            INotificationService notificationService,
            IConversationRepository conversationRepository,
            IUserRepository userRepository,
            IStripePaymentService stripePaymentService,
            ILocationStaffRepository locationStaffRepository,
            IEmployeeServiceEligibilityRepository eligibilityRepository,
            IWorkingTimeService workingTime,
            IAuditEventWriter audit,
            IApplicationTransactionManager transactions,
            ILogger<CreateBookingCommandHandler> logger,
            IMerchantPaymentContext merchant,
            IBusinessScopeAccessor scope,
            IPaymentCustomerRepository paymentCustomers
        )
        {
            _bookingRepository = bookingRepository;
            _mapper = mapper;
            _serviceRepository = serviceRepository;
            _mediator = mediator;
            _notificationService = notificationService;
            _conversationRepository = conversationRepository;
            _userRepository = userRepository;
            _stripePaymentService = stripePaymentService;
            _locationStaffRepository = locationStaffRepository;
            _eligibilityRepository = eligibilityRepository;
            _workingTime = workingTime;
            _audit = audit;
            _transactions = transactions;
            _logger = logger;
            _merchant = merchant;
            _scope = scope;
            _paymentCustomers = paymentCustomers;
        }

        public async Task<OperationResult<BookingModel>> Handle(CreateBookingCommand request, CancellationToken cancellationToken)
        {
            try
            {
                PaymentIntentInfo? verifiedPayment = null;
                string? paymentAccount = null;
                if (!string.IsNullOrWhiteSpace(request.Booking.PaymentIntentId))
                {
                    var existing = await _bookingRepository.GetByPaymentIntentInOrganizationAsync(request.Booking.PaymentIntentId);
                    if (existing is not null)
                        return existing.UserId == request.Booking.UserId
                            ? OperationResult<BookingModel>.Success(existing)
                            : OperationResult<BookingModel>.Failure("Betalningen kan inte användas.", OperationFailureType.Forbidden);
                    var account = await _merchant.RequireConnectedAccountAsync();
                    if (!account.Successful)
                        return OperationResult<BookingModel>.Failure(account.Error!, OperationFailureType.ExternalDependency);
                    paymentAccount = account.Data!;
                    verifiedPayment = await _stripePaymentService.GetPaymentIntentAsync(
                        paymentAccount, request.Booking.PaymentIntentId, cancellationToken);
                    if (verifiedPayment is null || verifiedPayment.Status != "succeeded")
                        return OperationResult<BookingModel>.Failure("Betalningen kunde inte verifieras.", OperationFailureType.ExternalDependency);
                    if (verifiedPayment.Refunded)
                        return OperationResult<BookingModel>.Failure("Betalningen är redan återbetald.");
                    if (!PaymentMatches(request.Booking, verifiedPayment.Metadata))
                        return OperationResult<BookingModel>.Failure("Betalningen kan inte användas för den här bokningen.", OperationFailureType.Forbidden);
                }

                // 1) Hämta tjänsten
                var service = await _serviceRepository.GetServiceByIdAsync(request.Booking.ServiceId);
                if (service == null)
                {
                    return await RejectAsync(request.Booking, verifiedPayment, paymentAccount,
                        "service_unavailable", "Behandlingen kunde inte hittas.", OperationFailureType.NotFound, cancellationToken);
                }

                if (service.Duration <= TimeSpan.Zero)
                    return await RejectAsync(request.Booking, verifiedPayment, paymentAccount,
                        "duration_unavailable", "Behandlingen går inte att boka just nu.", OperationFailureType.Validation, cancellationToken);
                var canonicalEnd = request.Booking.StartTime.Add(service.Duration);
                if (verifiedPayment is not null && request.Booking.EndTime != canonicalEnd)
                    return await RejectAsync(request.Booking, verifiedPayment, paymentAccount,
                        "duration_changed", "Behandlingens längd har ändrats.", OperationFailureType.Validation, cancellationToken);
                request.Booking.EndTime = canonicalEnd;

                var employeeId = request.Booking.EmployeeId;
                if (!string.IsNullOrWhiteSpace(employeeId) &&
                    (!await _locationStaffRepository.IsActiveEmployeeAsync(employeeId) ||
                     // ADR 0012: eligibility-saknad är oskiljbar från okänd anställd.
                     !await _eligibilityRepository.IsEligibleAsync(employeeId, service.Id)))
                {
                    return await RejectAsync(request.Booking, verifiedPayment, paymentAccount,
                        "employee_unavailable", "Medarbetaren går inte att boka just nu.", OperationFailureType.NotFound, cancellationToken);
                }

                // ADR 0013: tiden måste ligga inom en arbetsdag utan frånvaro —
                // samma definition som availability bygger sina slots på.
                if (!string.IsNullOrWhiteSpace(employeeId) &&
                    !await _workingTime.IsWithinWorkingTimeAsync(
                        employeeId, request.Booking.StartTime, request.Booking.EndTime))
                {
                    return await RejectAsync(request.Booking, verifiedPayment, paymentAccount,
                        "working_time_changed", "Den valda tiden är inte längre tillgänglig. Välj en annan tid.", OperationFailureType.Validation, cancellationToken);
                }

                // Betalning: när Stripe är konfigurerat krävs antingen en online-betalning
                // (PaymentIntent) ELLER ett sparat kort (kort-på-fil, betala på plats).
                // Utan Stripe (lokal dev) bokas kortlöst.
                var paymentMethodId = request.Booking.PaymentMethodId;
                var paymentIntentId = request.Booking.PaymentIntentId;
                if (_stripePaymentService.IsConfigured
                    && string.IsNullOrWhiteSpace(paymentMethodId)
                    && string.IsNullOrWhiteSpace(paymentIntentId))
                {
                    return OperationResult<BookingModel>.Failure("Betalning eller sparat kort krävs för att boka.");
                }

                // 2) Skapa & spara bokning
                var booking = _mapper.ToBookingModel(request.Booking);
                booking.Id = Guid.NewGuid();

                booking.EndTime = canonicalEnd;
                if (verifiedPayment is not null)
                {
                    if (verifiedPayment.AmountReceivedMinorUnit != PaymentAmounts.ToMinorUnit(service.Price))
                        return await RejectAsync(request.Booking, verifiedPayment, paymentAccount,
                            "amount_mismatch", "Betalt belopp stämmer inte med behandlingens pris.", OperationFailureType.Validation, cancellationToken);
                    booking.StripePaymentIntentId = paymentIntentId;
                    booking.AmountPaid = service.Price;
                    booking.PaymentStatus = PaymentStatus.PaidInFull;
                }
                else if (!string.IsNullOrWhiteSpace(paymentMethodId))
                {
                    var account = await _merchant.RequireConnectedAccountAsync();
                    if (!account.Successful)
                        return OperationResult<BookingModel>.Failure(account.Error!, account.FailureType!.Value);
                    var customer = await _paymentCustomers.GetForUserAsync(request.Booking.UserId);
                    var setup = string.IsNullOrWhiteSpace(request.Booking.SetupIntentId) ? null :
                        await _stripePaymentService.GetSetupIntentAsync(account.Data!, request.Booking.SetupIntentId, cancellationToken);
                    if (customer is null || setup is null || setup.Status != "succeeded" ||
                        setup.CustomerId != customer.StripeCustomerId || setup.PaymentMethodId != paymentMethodId || setup.Card is null)
                        return OperationResult<BookingModel>.Failure("Kortet kunde inte verifieras. Spara kortet igen innan du bokar.");
                    booking.StripePaymentMethodId = setup.PaymentMethodId;
                    booking.CardBrand = setup.Card.Brand;
                    booking.CardLast4 = setup.Card.Last4;
                }
                // Assign employee only if provided; chat activates first when employee exists
                booking.EmployeeId = employeeId;

                // ADR 0015: conversation, booking och mandatory audit måste vinna eller
                // rullas tillbaka tillsammans. Serializable behåller slot-race-skyddet.
                await using var transaction = await _transactions.BeginAsync(
                    ApplicationTransactionIsolation.Serializable, cancellationToken);

                if (!string.IsNullOrWhiteSpace(employeeId) &&
                    (!await _locationStaffRepository.IsActiveEmployeeAsync(employeeId) ||
                     !await _eligibilityRepository.IsEligibleAsync(employeeId, service.Id) ||
                     !await _workingTime.IsWithinWorkingTimeAsync(employeeId, booking.StartTime, booking.EndTime)))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return await RejectAsync(request.Booking, verifiedPayment, paymentAccount,
                        "working_time_changed", "Den valda tiden är inte längre tillgänglig.", OperationFailureType.Conflict, cancellationToken);
                }

                // Create conversation only when an employee is assigned
                if (!string.IsNullOrWhiteSpace(employeeId))
                {
                    var participantIds = new List<Guid>();
                    if (Guid.TryParse(booking.UserId, out var patientGuid))
                    {
                        participantIds.Add(patientGuid);
                    }
                    if (Guid.TryParse(employeeId, out var employeeGuid))
                    {
                        participantIds.Add(employeeGuid);
                    }

                    var conversation = new ConversationModel
                    {
                        Id = Guid.NewGuid(),
                        ParticipantIds = participantIds,
                        CreatedAt = DateTime.UtcNow
                    };
                    await _conversationRepository.CreateAsync(conversation);

                    booking.ConversationId = conversation.Id;
                }

                // Staged direkt före insert → auditraden följer med i samma
                // SaveChanges/transaktion som bokningen (obligatorisk-atomisk, ADR 0011).
                _audit.StageMandatory(new AuditEventDraft(
                    AuditActions.BookingCreated,
                    AuditTargetTypes.Booking,
                    booking.Id.ToString(),
                    AuditOutcome.Success,
                    AuditMetadata.Creation(
                        booking.PaymentStatus == PaymentStatus.PaidInFull,
                        booking.StripePaymentIntentId),
                    IncludeLocation: true));
                var added = await _bookingRepository.TryAddIfNoConflictAsync(booking);
                if (!added)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    // Insatsen avbröts — auditraden får inte smitta en senare save.
                    _audit.DiscardStaged();
                    return await RejectAsync(request.Booking, verifiedPayment, paymentAccount,
                        "slot_conflict", "Den valda tiden är inte längre tillgänglig. Välj en annan tid.",
                        OperationFailureType.Validation, cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);

                // Notiser är efterföljande side effects. En redan committad bokning får
                // inte rapporteras som misslyckad och locka kunden att boka en gång till.
                var title = "Bokningsbekräftelse";
                var message = $"Din bokning för {service.Name} den {booking.StartTime:yyyy-MM-dd HH:mm} har bekräftats.";
                try
                {
                    var notificationCommand = new CreateNotificationCommand
                    {
                        Title = title,
                        Message = message,
                        UserId = booking.UserId!,
                        Type = NotificationType.BookingConfirmation,
                        BookingId = booking.Id
                    };
                    await _mediator.Send(notificationCommand, cancellationToken);

                    await _notificationService.SendBookingNotificationAsync(
                        booking.UserId!,
                        title,
                        message,
                        NotificationType.BookingConfirmation,
                        booking.Id,
                        NotificationDeliveryScope.FromBooking(booking)
                    );
                }
                catch (Exception notificationException)
                {
                    _logger.LogError(notificationException,
                        "Booking {BookingId} committed but confirmation notification failed",
                        booking.Id);
                }

                return OperationResult<BookingModel>.Success(booking);
            }
            catch (Exception ex) when (ex is BusinessScopeUnavailableException or BusinessAccessDeniedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Booking creation failed");
                // Städa bort en eventuellt stage:ad auditrad från det avbrutna försöket.
                _audit.DiscardStaged();

                // Race-förloraren när två avstämningar (retur + webhook) tävlar om samma
                // betalning stoppas av det unika indexet på StripePaymentIntentId →
                // svara "redan kopplad" istället för ett generiskt fel. Ingen refund:
                // pengarna hör till vinnarens bokning.
                if (!string.IsNullOrWhiteSpace(request.Booking.PaymentIntentId))
                {
                    var raceWinner = await _bookingRepository.GetByPaymentIntentInOrganizationAsync(
                        request.Booking.PaymentIntentId);
                    if (raceWinner != null)
                    {
                        return raceWinner.UserId == request.Booking.UserId
                            ? OperationResult<BookingModel>.Success(raceWinner)
                            : OperationResult<BookingModel>.Failure(
                                "Betalningen kan inte användas.", OperationFailureType.Forbidden);
                    }
                }
                return OperationResult<BookingModel>.Failure(
                    "Bokningen kunde inte slutföras. Försök igen med samma betalning eller kontakta kliniken.",
                    OperationFailureType.ExternalDependency);
            }
        }
        private bool PaymentMatches(CreateBookingDTO booking, IReadOnlyDictionary<string, string> metadata)
        {
            var scope = _scope.Current;
            return metadata.TryGetValue("userId", out var user) && user == booking.UserId &&
                metadata.TryGetValue("serviceId", out var service) && Guid.TryParse(service, out var serviceId) && serviceId == booking.ServiceId &&
                metadata.TryGetValue("employeeId", out var employee) && employee == booking.EmployeeId &&
                metadata.TryGetValue("startTime", out var start) && DateTime.TryParse(start, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var startTime) &&
                DateTime.SpecifyKind(startTime, DateTimeKind.Unspecified) == booking.StartTime &&
                metadata.TryGetValue("endTime", out var end) && DateTime.TryParse(end, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var endTime) &&
                DateTime.SpecifyKind(endTime, DateTimeKind.Unspecified) == booking.EndTime &&
                (!metadata.TryGetValue("locationId", out var location) || Guid.TryParse(location, out var locationId) && locationId == scope.LocationId) &&
                (!metadata.TryGetValue("tenantId", out var tenant) || tenant == scope.TenantId.ToString()) &&
                (!metadata.TryGetValue("organizationId", out var organization) || organization == scope.OrganizationId.ToString());
        }

        private async Task<OperationResult<BookingModel>> RejectAsync(CreateBookingDTO booking,
            PaymentIntentInfo? verifiedPayment, string? account, string reason, string message,
            OperationFailureType failureType, CancellationToken cancellationToken)
        {
            if (verifiedPayment is null)
                return OperationResult<BookingModel>.Failure(message, failureType);
            var existing = await _bookingRepository.GetByPaymentIntentInOrganizationAsync(booking.PaymentIntentId!);
            if (existing is not null)
                return existing.UserId == booking.UserId ? OperationResult<BookingModel>.Success(existing) :
                    OperationResult<BookingModel>.Failure("Betalningen kan inte användas.", OperationFailureType.Forbidden);
            var key = PaymentIdempotency.Key(account!, $"booking-rejected-{booking.PaymentIntentId}");
            var refund = await _stripePaymentService.RefundAsync(account!, booking.PaymentIntentId!, null, key, cancellationToken);
            await _audit.AppendBestEffortAsync(new AuditEventDraft(AuditActions.BookingPaymentAutoRefunded,
                AuditTargetTypes.PaymentIntent, booking.PaymentIntentId!,
                refund.Succeeded ? AuditOutcome.Success : AuditOutcome.Failed,
                AuditMetadata.AutoRefund(reason, $"booking-rejected-{booking.PaymentIntentId}"), IncludeLocation: true), cancellationToken);
            return OperationResult<BookingModel>.Failure(refund.Succeeded
                ? message + " Din betalning återbetalas automatiskt."
                : message + " Återbetalningen kunde inte genomföras. Försök slutföra igen eller kontakta kliniken.",
                refund.Succeeded ? failureType : OperationFailureType.ExternalDependency);
        }
    }
}
