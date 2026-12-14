using System.Globalization;
using Application_Layer.Commands.BookingCommands.CreateBooking;
using Application_Layer.Commands.BookingCommands.ReconcileNoShowFee;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Commands.BookingCommands.ReconcilePaidBooking
{
    public class ReconcilePaidBookingCommandHandler
        : IRequestHandler<ReconcilePaidBookingCommand, OperationResult<BookingModel>>
    {
        private readonly IStripePaymentService _stripe;
        private readonly IBookingRepository _bookingRepository;
        private readonly IMediator _mediator;
        private readonly ILogger<ReconcilePaidBookingCommandHandler> _logger;
        private readonly IAuditEventWriter _audit;
        private readonly IMerchantPaymentContext _merchant;
        private readonly IBusinessScopeAccessor _scope;
        private readonly IBusinessScopeResolver _resolver;
        private readonly IBusinessScopeDirectory _directory;
        private readonly IBusinessScopeDispatcher _dispatcher;
        private readonly IPaymentReconciliationLock _paymentLock;

        public ReconcilePaidBookingCommandHandler(
            IStripePaymentService stripe,
            IBookingRepository bookingRepository,
            IMediator mediator,
            ILogger<ReconcilePaidBookingCommandHandler> logger,
            IAuditEventWriter audit,
            IMerchantPaymentContext merchant, IBusinessScopeAccessor scope, IBusinessScopeResolver resolver,
            IBusinessScopeDirectory directory, IBusinessScopeDispatcher dispatcher, IPaymentReconciliationLock paymentLock)
        {
            _stripe = stripe;
            _bookingRepository = bookingRepository;
            _mediator = mediator;
            _logger = logger;
            _audit = audit;
            _merchant = merchant;
            _scope = scope; _resolver = resolver; _directory = directory; _dispatcher = dispatcher; _paymentLock = paymentLock;
        }

        public async Task<OperationResult<BookingModel>> Handle(
            ReconcilePaidBookingCommand request, CancellationToken cancellationToken)
        {
            // ADR 0005: betalningen finns på klinikens anslutna konto.
            var connectedAccountResult = await _merchant.RequireConnectedAccountAsync();
            if (!connectedAccountResult.Successful)
            {
                return OperationResult<BookingModel>.Failure(
                    connectedAccountResult.Error!, OperationFailureType.ExternalDependency);
            }

            var connectedAccount = connectedAccountResult.Data!;

            // Idempotens FÖRST (före Stripe-anrop och tidskontroller): är betalningen redan
            // kopplad svarar vi alltid "redan kopplad" — även om tiden hunnit passera.
            var existingBooking = await _bookingRepository.GetByPaymentIntentInOrganizationAsync(request.PaymentIntentId);
            if (existingBooking != null)
            {
                return request.RequestingUserId == null || request.RequestingUserId == existingBooking.UserId
                    ? OperationResult<BookingModel>.Success(existingBooking)
                    : OperationResult<BookingModel>.Failure(
                        "Betalningen kan inte användas.", OperationFailureType.Forbidden);
            }

            var info = await _stripe.GetPaymentIntentAsync(
                connectedAccount, request.PaymentIntentId, cancellationToken);
            if (info == null)
            {
                return OperationResult<BookingModel>.Failure(
                    "Betalningen kunde inte hämtas.", OperationFailureType.ExternalDependency);
            }
            if (info.Status != "succeeded")
            {
                // T.ex. en redirect som ännu inte slutförts — webhooken tar den när den blir klar.
                return OperationResult<BookingModel>.Failure(
                    "Betalningen är inte slutförd ännu.", OperationFailureType.ExternalDependency);
            }
            if (NoShowFeePayment.IsFee(info.Metadata))
            {
                if (request.RequestingUserId is not null)
                    return OperationResult<BookingModel>.Failure("Avgiften kan inte användas som bokningsbetalning.", OperationFailureType.Forbidden);
                return await _mediator.Send(new ReconcileNoShowFeeCommand(request.PaymentIntentId), cancellationToken);
            }
            if (info.Refunded)
            {
                return OperationResult<BookingModel>.Failure("Betalningen är återbetald och kan inte användas.");
            }

            var m = info.Metadata;
            if (!m.TryGetValue("userId", out var userId) || string.IsNullOrWhiteSpace(userId)
                || !m.TryGetValue("serviceId", out var serviceIdStr) || !Guid.TryParse(serviceIdStr, out var serviceId)
                || !m.TryGetValue("startTime", out var startStr)
                || !DateTime.TryParse(startStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var startTime)
                || !m.TryGetValue("endTime", out var endStr)
                || !DateTime.TryParse(endStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var endTime))
            {
                _logger.LogError("PaymentIntent {PaymentIntentId} saknar bokningsuppgifter i metadatan", request.PaymentIntentId);
                return OperationResult<BookingModel>.Failure("Betalningens bokningsuppgifter saknas.");
            }
            m.TryGetValue("employeeId", out var employeeId);

            // Bokningstider är svensk väggtid med Kind=Unspecified (SwedishTime-kontraktet).
            // Lås Kind explicit så en framtida offset i metadatan inte förskjuter tiden.
            startTime = DateTime.SpecifyKind(startTime, DateTimeKind.Unspecified);
            endTime = DateTime.SpecifyKind(endTime, DateTimeKind.Unspecified);

            // Ägarskap: en inloggad användare får bara slutföra sin egen betalning.
            // (Webhooken skickar RequestingUserId=null — där är Stripe-signaturen auktoriseringen.)
            if (request.RequestingUserId != null && request.RequestingUserId != userId)
            {
                return OperationResult<BookingModel>.Failure(
                    "Betalningen tillhör en annan användare.", OperationFailureType.Forbidden);
            }

            var current = _scope.Current;
            if ((m.TryGetValue("tenantId", out var tenant) && tenant != current.TenantId.ToString()) ||
                (m.TryGetValue("organizationId", out var organization) && organization != current.OrganizationId.ToString()))
                return OperationResult<BookingModel>.Failure("Betalningen tillhör inte den här kliniken.", OperationFailureType.Forbidden);

            Guid targetLocation;
            if (m.TryGetValue("locationId", out var location))
            {
                if (!Guid.TryParse(location, out targetLocation))
                    return OperationResult<BookingModel>.Failure("Betalningens salong kunde inte verifieras.", OperationFailureType.Forbidden);
            }
            else
            {
                // Compatibility for intents issued before location metadata existed:
                // only the configured default, never the browser's selected salon.
                var defaultScope = await _resolver.ResolveDefaultAsync(request.RequestingUserId, cancellationToken);
                if (defaultScope is null)
                    return OperationResult<BookingModel>.Failure("Kliniken kunde inte hämtas.", OperationFailureType.ExternalDependency);
                targetLocation = defaultScope.LocationId;
            }
            if (targetLocation != current.LocationId)
            {
                var scopes = await _directory.GetActiveLocationScopesAsync(cancellationToken);
                var target = scopes.FirstOrDefault(candidate => candidate.LocationId == targetLocation &&
                    candidate.TenantId == current.TenantId && candidate.OrganizationId == current.OrganizationId);
                if (target is not null)
                    return await _dispatcher.SendAsync(request, target, cancellationToken);
                // A closed/removed salon cannot silently turn into a default-salon booking.
            }

            await using var paymentLease = await _paymentLock.AcquireAsync(connectedAccount, request.PaymentIntentId, cancellationToken);
            var winner = await _bookingRepository.GetByPaymentIntentInOrganizationAsync(request.PaymentIntentId);
            if (winner is not null)
                return request.RequestingUserId is null || winner.UserId == request.RequestingUserId
                    ? OperationResult<BookingModel>.Success(winner)
                    : OperationResult<BookingModel>.Failure("Betalningen kan inte användas.", OperationFailureType.Forbidden);
            var latest = await _stripe.GetPaymentIntentAsync(connectedAccount, request.PaymentIntentId, cancellationToken);
            if (latest is null || latest.Status != "succeeded")
                return OperationResult<BookingModel>.Failure("Betalningen kunde inte verifieras.", OperationFailureType.ExternalDependency);
            if (latest.Refunded)
                return OperationResult<BookingModel>.Failure("Betalningen är redan återbetald.");
            if (latest.Metadata.Count != m.Count || m.Any(pair => !latest.Metadata.TryGetValue(pair.Key, out var value) || value != pair.Value))
                return OperationResult<BookingModel>.Failure("Betalningen har ändrats. Försök igen.", OperationFailureType.ExternalDependency);

            // Tiden hann passera innan avstämningen (t.ex. webhook-omleverans långt senare).
            // En bokning bakåt i tiden är meningslös — återbetala istället för att låta
            // valideringen kasta och pengarna fastna.
            if (startTime <= SwedishTime.Now || targetLocation != current.LocationId)
            {
                var expiredKey = PaymentIdempotency.Key(
                    connectedAccount, $"reconcile-expired-refund-{request.PaymentIntentId}");
                var refund = await _stripe.RefundAsync(
                    connectedAccount, request.PaymentIntentId, amountMinorUnit: null,
                    expiredKey, cancellationToken);
                _logger.LogWarning(
                    "Betalning {PaymentIntentId} stämdes av efter att tiden passerat — återbetalning {Result}",
                    request.PaymentIntentId, refund.Succeeded ? "genomförd" : "MISSLYCKADES");
                await _audit.AppendBestEffortAsync(new AuditEventDraft(
                    AuditActions.BookingPaymentAutoRefunded,
                    AuditTargetTypes.PaymentIntent,
                    request.PaymentIntentId,
                    refund.Succeeded ? AuditOutcome.Success : AuditOutcome.Failed,
                    AuditMetadata.AutoRefund("reconcile_expired", $"reconcile-expired-refund-{request.PaymentIntentId}")),
                    cancellationToken);
                return OperationResult<BookingModel>.Failure(
                    refund.Succeeded
                        ? "Bokningen kan inte längre genomföras. Din betalning återbetalas automatiskt."
                        : "Bokningen kan inte genomföras och återbetalningen kunde inte slutföras. Kontakta kliniken.",
                    refund.Succeeded
                        ? OperationFailureType.Validation
                        : OperationFailureType.ExternalDependency);
            }

            // Återanvänd det ordinarie bokningsflödet: det verifierar beloppet mot Stripe,
            // skyddar mot dubbel användning av samma betalning och auto-återbetalar vid
            // slot-konflikt. Så både /payment-return och webhooken blir idempotenta.
            var dto = new CreateBookingDTO
            {
                UserId = userId,
                ServiceId = serviceId,
                StartTime = startTime,
                EndTime = endTime,
                EmployeeId = employeeId ?? string.Empty,
                PaymentIntentId = request.PaymentIntentId,
            };
            try
            {
                return await _mediator.Send(new CreateBookingCommand(dto), cancellationToken);
            }
            catch (ValidationException ex)
            {
                // Metadatan är serverside-satt så detta ska inte hända — men om det gör det
                // får det aldrig bli en 500-loop mot Stripe (webhooks görs om i dagar).
                _logger.LogError(ex, "Valideringsfel vid avstämning av betalning {PaymentIntentId}", request.PaymentIntentId);
                var refund = await _stripe.RefundAsync(connectedAccount, request.PaymentIntentId, null,
                    PaymentIdempotency.Key(connectedAccount, $"booking-rejected-{request.PaymentIntentId}"), cancellationToken);
                await _audit.AppendBestEffortAsync(new AuditEventDraft(
                    AuditActions.BookingPaymentAutoRefunded, AuditTargetTypes.PaymentIntent, request.PaymentIntentId,
                    refund.Succeeded ? AuditOutcome.Success : AuditOutcome.Failed,
                    AuditMetadata.AutoRefund("reconcile_validation", $"booking-rejected-{request.PaymentIntentId}")), cancellationToken);
                return OperationResult<BookingModel>.Failure(refund.Succeeded
                    ? "Bokningen kunde inte genomföras. Din betalning återbetalas automatiskt."
                    : "Bokningen kunde inte genomföras. Kontakta kliniken för hjälp med återbetalningen.",
                    refund.Succeeded ? OperationFailureType.Validation : OperationFailureType.ExternalDependency);
            }
        }
    }
}
