using Application_Layer.Commands.BookingCommands.ReconcileNoShowFee;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using FakeItEasy;
using Test_Layer.TestDoubles;

namespace Test_Layer.BookingTests;

[TestFixture]
public class ReconcileNoShowFeeCommandHandlerTests
{
    private IStripePaymentService _stripe = null!;
    private IBookingRepository _bookings = null!;
    private AuditActorContext _actor = null!;
    private BookingModel _booking = null!;
    private Dictionary<string, string> _metadata = null!;
    private ReconcileNoShowFeeCommandHandler _handler = null!;
    private const string Intent = "pi_no_show";
    private const string RefundKey = MerchantPaymentFakes.ConnectedAccountId + ":noshow-unrecorded-" + Intent;

    [SetUp]
    public void SetUp()
    {
        _stripe = A.Fake<IStripePaymentService>(); _bookings = A.Fake<IBookingRepository>();
        _actor = new AuditActorContext(); _actor.UseIntegrationActor(AuditIntegrations.StripeWebhook);
        var scope = BookingReviewFakes.Scope;
        _booking = new BookingModel { Id = Guid.NewGuid(), TenantId = scope.TenantId,
            OrganizationId = scope.OrganizationId, LocationId = scope.LocationId,
            Status = BookingStatus.Active, StartTime = SwedishTime.Now.AddHours(-2) };
        _metadata = new Dictionary<string, string> { ["purpose"] = NoShowFeePayment.Purpose,
            ["bookingId"] = _booking.Id.ToString(), ["tenantId"] = scope.TenantId.ToString(),
            ["organizationId"] = scope.OrganizationId.ToString(), ["locationId"] = scope.LocationId.ToString() };
        A.CallTo(() => _bookings.GetByIdInOrganizationAsync(_booking.Id)).ReturnsLazily(() => _booking);
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, Intent, A<CancellationToken>._))
            .ReturnsLazily(() => new PaymentIntentInfo("succeeded", 20000, false, _metadata));
        A.CallTo(() => _stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, Intent, null, RefundKey, A<CancellationToken>._))
            .Returns(new StripeRefundResult(true, null));
        _handler = MakeHandler(_actor);
    }

    private ReconcileNoShowFeeCommandHandler MakeHandler(IAuditActorContext actor) => new(
        _stripe, MerchantPaymentFakes.Connected(), _bookings, BookingReviewFakes.MutationLock(),
        BookingReviewFakes.Accessor(), A.Fake<IBusinessScopeDispatcher>(), actor, A.Fake<IAuditEventWriter>());

    [TestCase(BookingStatus.Active)]
    [TestCase(BookingStatus.Arrived)]
    [TestCase(BookingStatus.InProgress)]
    [TestCase(BookingStatus.Completed)]
    [TestCase(BookingStatus.Cancelled)]
    [TestCase(BookingStatus.NoShow)]
    public async Task An_unrecorded_charge_is_refunded_without_rewriting_visit_state(BookingStatus status)
    {
        _booking.Status = status;
        var result = await _handler.Handle(new(Intent), CancellationToken.None);
        Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.Validation));
        Assert.That(_booking.Status, Is.EqualTo(status));
        Assert.That(_booking.NoShowFeeChargedAt, Is.Null);
        A.CallTo(() => _stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, Intent, null, RefundKey, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _bookings.UpdateAsync(A<BookingModel>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task A_committed_fee_is_acknowledged_without_refunding()
    {
        _booking.Status = BookingStatus.NoShow; _booking.NoShowFeeChargedAt = SwedishTime.Now;
        var result = await _handler.Handle(new(Intent), CancellationToken.None);
        Assert.That(result.Successful, Is.True);
        AssertNoRefund();
    }

    [Test]
    public async Task The_marker_is_read_again_after_the_command_releases_its_lock()
    {
        var before = new BookingModel { Id = _booking.Id, TenantId = _booking.TenantId,
            OrganizationId = _booking.OrganizationId, LocationId = _booking.LocationId };
        _booking.NoShowFeeChargedAt = SwedishTime.Now;
        A.CallTo(() => _bookings.GetByIdInOrganizationAsync(_booking.Id)).ReturnsNextFromSequence(before, _booking);
        var result = await _handler.Handle(new(Intent), CancellationToken.None);
        Assert.That(result.Successful, Is.True); AssertNoRefund();
    }

    [Test]
    public async Task Legacy_booking_id_only_metadata_is_recovered_after_ownership_lookup()
    {
        _metadata = new Dictionary<string, string> { ["bookingId"] = _booking.Id.ToString() };
        var result = await _handler.Handle(new(Intent), CancellationToken.None);
        Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.Validation));
        A.CallTo(() => _stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, Intent, null, RefundKey, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [TestCase("tenantId")]
    [TestCase("organizationId")]
    [TestCase("locationId")]
    public async Task Foreign_payment_scope_cannot_trigger_a_refund(string key)
    {
        _metadata[key] = Guid.NewGuid().ToString();
        var result = await _handler.Handle(new(Intent), CancellationToken.None);
        Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.Forbidden)); AssertNoRefund();
    }

    [Test]
    public async Task Ordinary_booking_metadata_is_not_a_legacy_fee()
    {
        _metadata = new Dictionary<string, string> { ["bookingId"] = _booking.Id.ToString(), ["userId"] = "owner" };
        var result = await _handler.Handle(new(Intent), CancellationToken.None);
        Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.Forbidden)); AssertNoRefund();
    }

    [Test]
    public async Task A_known_foreign_booking_id_is_not_authority_to_refund()
    {
        A.CallTo(() => _bookings.GetByIdInOrganizationAsync(_booking.Id)).Returns((BookingModel?)null);
        var result = await _handler.Handle(new(Intent), CancellationToken.None);
        Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.Forbidden)); AssertNoRefund();
    }

    [Test]
    public async Task Recovery_requires_the_verified_stripe_integration_actor()
    {
        var result = await MakeHandler(new AuditActorContext()).Handle(new(Intent), CancellationToken.None);
        Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.Forbidden)); AssertNoRefund();
        A.CallTo(() => _stripe.GetPaymentIntentAsync(A<string>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task A_transient_read_under_the_lock_remains_retryable()
    {
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, Intent, A<CancellationToken>._))
            .ReturnsNextFromSequence(new PaymentIntentInfo("succeeded", 20000, false, _metadata), null);
        var result = await _handler.Handle(new(Intent), CancellationToken.None);
        Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.ExternalDependency)); AssertNoRefund();
    }

    [Test]
    public async Task A_partially_refunded_unrecorded_fee_refunds_the_remaining_balance()
    {
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, Intent, A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 20000, true, _metadata, AmountRefundedMinorUnit: 5000));
        await _handler.Handle(new(Intent), CancellationToken.None);
        // Stripe's omitted amount refunds the unrefunded remainder.
        A.CallTo(() => _stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, Intent, null, RefundKey, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Refund_failures_retry_with_the_same_key_and_refunded_delivery_does_not_repeat_it()
    {
        A.CallTo(() => _stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, Intent, null, RefundKey, A<CancellationToken>._))
            .ReturnsNextFromSequence(new StripeRefundResult(false, "temporary"), new StripeRefundResult(true, null));
        var first = await _handler.Handle(new(Intent), CancellationToken.None);
        var retry = await _handler.Handle(new(Intent), CancellationToken.None);
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, Intent, A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 20000, true, _metadata, AmountRefundedMinorUnit: 20000));
        var duplicate = await _handler.Handle(new(Intent), CancellationToken.None);
        Assert.That(first.FailureType, Is.EqualTo(OperationFailureType.ExternalDependency));
        Assert.That(retry.FailureType, Is.EqualTo(OperationFailureType.Validation));
        Assert.That(duplicate.FailureType, Is.EqualTo(OperationFailureType.Validation));
        A.CallTo(() => _stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, Intent, null, RefundKey, A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly();
    }

    private void AssertNoRefund() => A.CallTo(() => _stripe.RefundAsync(
        A<string>._, A<string>._, A<long?>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
}
