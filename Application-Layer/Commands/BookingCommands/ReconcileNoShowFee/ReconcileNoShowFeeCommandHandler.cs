using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.BookingCommands.ReconcileNoShowFee;

public sealed class ReconcileNoShowFeeCommandHandler(
    IStripePaymentService stripe, IMerchantPaymentContext merchant,
    IBookingRepository bookings, IBookingMutationLock mutationLock,
    IBusinessScopeAccessor scope, IBusinessScopeDispatcher dispatcher,
    IAuditActorContext actor, IAuditEventWriter audit)
    : IRequestHandler<ReconcileNoShowFeeCommand, OperationResult<BookingModel>>
{
    public async Task<OperationResult<BookingModel>> Handle(
        ReconcileNoShowFeeCommand request, CancellationToken cancellationToken)
    {
        if (actor.OverrideActor != AuditActor.ForIntegration(AuditIntegrations.StripeWebhook))
            return Forbidden();

        var account = await merchant.RequireConnectedAccountAsync();
        if (!account.Successful)
            return Retry("Klinikens betalningskonto kunde inte verifieras.");
        var info = await stripe.GetPaymentIntentAsync(account.Data!, request.PaymentIntentId, cancellationToken);
        if (info is null || info.Status != "succeeded")
            return Retry("Avgiften kunde inte verifieras.");
        if (!TryBookingId(info, out var bookingId)) return Forbidden();

        var booking = await bookings.GetByIdInOrganizationAsync(bookingId);
        if (booking is null || !MatchesScope(info, booking)) return Forbidden();
        if (booking.LocationId != scope.Current.LocationId)
            return await dispatcher.SendAsync(request, new BusinessScopeCoordinates(
                booking.TenantId, booking.OrganizationId, booking.LocationId), cancellationToken);

        // Normal webhooks wait for the charging command's commit. If that
        // command rolled back or died, compensate instead of inventing a visit.
        await using var lease = await mutationLock.AcquireAsync(bookingId, cancellationToken);
        booking = await bookings.GetByIdInOrganizationAsync(bookingId);
        info = await stripe.GetPaymentIntentAsync(account.Data!, request.PaymentIntentId, cancellationToken);
        if (info is null || info.Status != "succeeded") return Retry("Avgiften kunde inte verifieras.");
        if (booking is null || !TryBookingId(info, out var latestId) || latestId != bookingId ||
            !MatchesScope(info, booking)) return Forbidden();
        if (booking.NoShowFeeChargedAt.HasValue)
            return OperationResult<BookingModel>.Success(booking);
        if (info.AmountReceivedMinorUnit > 0 && info.AmountRefundedMinorUnit >= info.AmountReceivedMinorUnit)
            return OperationResult<BookingModel>.Failure("Avgiften är redan återbetald.");

        var refundKey = $"noshow-unrecorded-{request.PaymentIntentId}";
        var refund = await stripe.RefundAsync(account.Data!, request.PaymentIntentId, null,
            PaymentIdempotency.Key(account.Data!, refundKey), cancellationToken);
        await audit.AppendBestEffortAsync(new AuditEventDraft(
            AuditActions.BookingPaymentAutoRefunded, AuditTargetTypes.PaymentIntent,
            request.PaymentIntentId, refund.Succeeded ? AuditOutcome.Success : AuditOutcome.Failed,
            AuditMetadata.AutoRefund("noshow_not_recorded", refundKey), IncludeLocation: true), cancellationToken);
        return refund.Succeeded
            ? OperationResult<BookingModel>.Failure("Den oregistrerade avgiften återbetalas automatiskt.")
            : Retry("Avgiften kunde inte återbetalas.");
    }

    private bool MatchesScope(PaymentIntentInfo info, BookingModel booking)
    {
        var current = scope.Current;
        if (booking.TenantId != current.TenantId || booking.OrganizationId != current.OrganizationId)
            return false;
        if (info.Metadata.Count == 1) return true; // Exact legacy shape, owned booking already proved.
        return IsId("tenantId", booking.TenantId) && IsId("organizationId", booking.OrganizationId) &&
            IsId("locationId", booking.LocationId);

        bool IsId(string key, Guid expected) => info.Metadata.TryGetValue(key, out var value) &&
            Guid.TryParse(value, out var id) && id == expected;
    }

    private static bool TryBookingId(PaymentIntentInfo info, out Guid id)
    {
        id = Guid.Empty;
        return NoShowFeePayment.IsFee(info.Metadata) && info.Metadata.TryGetValue("bookingId", out var value) &&
            Guid.TryParse(value, out id) && id != Guid.Empty;
    }

    private static OperationResult<BookingModel> Forbidden() =>
        OperationResult<BookingModel>.Failure("Avgiften kan inte hanteras här.", OperationFailureType.Forbidden);
    private static OperationResult<BookingModel> Retry(string message) =>
        OperationResult<BookingModel>.Failure(message, OperationFailureType.ExternalDependency);
}
