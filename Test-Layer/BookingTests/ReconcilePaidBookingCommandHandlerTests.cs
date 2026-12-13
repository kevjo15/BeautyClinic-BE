using Application_Layer.Commands.BookingCommands.CreateBooking;
using Application_Layer.Commands.BookingCommands.ReconcilePaidBooking;
using Application_Layer.Commands.BookingCommands.ReconcileNoShowFee;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using FakeItEasy;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;

using Test_Layer.TestDoubles;

namespace Test_Layer.BookingTests;

/// <summary>Avstämning av en genomförd onlinebetalning till en bokning (retur/webhook).</summary>
[TestFixture]
public class ReconcilePaidBookingCommandHandlerTests
{
    private IStripePaymentService _stripe = null!;
    private IBookingRepository _bookingRepository = null!;
    private IMediator _mediator = null!;
    private IAuditEventWriter _audit = null!;
    private ReconcilePaidBookingCommandHandler _handler = null!;

    [SetUp]
    public void SetUp()
    {
        _stripe = A.Fake<IStripePaymentService>();
        _bookingRepository = A.Fake<IBookingRepository>();
        A.CallTo(() => _bookingRepository.GetByPaymentIntentInOrganizationAsync(A<string>._))
            .Returns((BookingModel?)null);
        _mediator = A.Fake<IMediator>();
        _audit = A.Fake<IAuditEventWriter>();
        A.CallTo(() => _stripe.IsConfigured).Returns(true);
        _handler = new ReconcilePaidBookingCommandHandler(
            _stripe, _bookingRepository, _mediator,
            NullLogger<ReconcilePaidBookingCommandHandler>.Instance, _audit, MerchantPaymentFakes.Connected(), Test_Layer.TestDoubles.BookingReviewFakes.Accessor(), Test_Layer.TestDoubles.BookingReviewFakes.Resolver(), A.Fake<IBusinessScopeDirectory>(), A.Fake<IBusinessScopeDispatcher>(), Test_Layer.TestDoubles.BookingReviewFakes.PaymentLock());
    }

    private static Dictionary<string, string> ValidMeta(DateTime? start = null) => new()
    {
        ["userId"] = "user-1",
        ["serviceId"] = Guid.NewGuid().ToString(),
        ["employeeId"] = Guid.NewGuid().ToString(),
        ["startTime"] = (start ?? DateTime.Now.AddDays(3)).ToString("o"),
        ["endTime"] = (start ?? DateTime.Now.AddDays(3)).AddMinutes(30).ToString("o"),
    };

    [Test]
    public async Task A_public_caller_cannot_use_a_no_show_fee_to_create_a_booking()
    {
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_fee", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 20000, false,
                new Dictionary<string, string> { ["bookingId"] = Guid.NewGuid().ToString() }));
        var result = await _handler.Handle(new ReconcilePaidBookingCommand("pi_fee", "user-1"), CancellationToken.None);
        Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.Forbidden));
        A.CallTo(() => _mediator.Send(A<ReconcileNoShowFeeCommand>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => _mediator.Send(A<CreateBookingCommand>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task A_fee_webhook_uses_fee_recovery_instead_of_paid_booking_creation()
    {
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_fee", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 20000, false,
                new Dictionary<string, string> { ["bookingId"] = Guid.NewGuid().ToString(), ["purpose"] = NoShowFeePayment.Purpose }));
        A.CallTo(() => _mediator.Send(A<ReconcileNoShowFeeCommand>._, A<CancellationToken>._))
            .Returns(OperationResult<BookingModel>.Failure("retry", OperationFailureType.ExternalDependency));
        var result = await _handler.Handle(new ReconcilePaidBookingCommand("pi_fee", null), CancellationToken.None);
        Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.ExternalDependency));
        A.CallTo(() => _mediator.Send(A<ReconcileNoShowFeeCommand>.That.Matches(c => c.PaymentIntentId == "pi_fee"), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _mediator.Send(A<CreateBookingCommand>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenSucceededWithMetadata_SendsCreateBooking()
    {
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_1", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 200000, false, ValidMeta()));
        A.CallTo(() => _mediator.Send(A<CreateBookingCommand>._, A<CancellationToken>._))
            .Returns(OperationResult<BookingModel>.Success(new BookingModel { UserId = "user-1" }));

        var result = await _handler.Handle(new ReconcilePaidBookingCommand("pi_1", "user-1"), CancellationToken.None);

        Assert.That(result.Successful, Is.True);
        A.CallTo(() => _mediator.Send(
                A<CreateBookingCommand>.That.Matches(c => c.Booking.PaymentIntentId == "pi_1"
                    && c.Booking.UserId == "user-1"),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Handle_WhenPaymentAlreadyLinked_ReturnsExistingBookingWithoutStripeCall()
    {
        // Idempotens: webhooken och returflödet kan båda stämma av samma betalning.
        var existing = new BookingModel { Id = Guid.NewGuid(), UserId = "user-1" };
        A.CallTo(() => _bookingRepository.GetByPaymentIntentInOrganizationAsync("pi_dup")).Returns(existing);

        var result = await _handler.Handle(new ReconcilePaidBookingCommand("pi_dup", "user-1"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True);
            Assert.That(result.Data, Is.SameAs(existing));
        });
        A.CallTo(() => _stripe.GetPaymentIntentAsync(A<string>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => _mediator.Send(A<CreateBookingCommand>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenCallerDoesNotOwnPayment_ReturnsForbidden()
    {
        // Användare A får inte slutföra användare B:s betalning.
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_1", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 200000, false, ValidMeta()));

        var result = await _handler.Handle(new ReconcilePaidBookingCommand("pi_1", "user-EVIL"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.Forbidden));
        });
        A.CallTo(() => _mediator.Send(A<CreateBookingCommand>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenWebhookWithoutUser_SkipsOwnershipCheck()
    {
        // Webhooken (RequestingUserId=null) auktoriseras av Stripe-signaturen.
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_1", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 200000, false, ValidMeta()));
        A.CallTo(() => _mediator.Send(A<CreateBookingCommand>._, A<CancellationToken>._))
            .Returns(OperationResult<BookingModel>.Success(new BookingModel { UserId = "user-1" }));

        var result = await _handler.Handle(new ReconcilePaidBookingCommand("pi_1", null), CancellationToken.None);

        Assert.That(result.Successful, Is.True);
    }

    [Test]
    public async Task Handle_WhenSlotAlreadyPassed_RefundsInsteadOfBooking()
    {
        // Sen omleverans av webhook: tiden har passerat → återbetala, boka inte.
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_late", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 200000, false, ValidMeta(SwedishTime.Now.AddHours(-2))));
        A.CallTo(() => _stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_late", null, $"{MerchantPaymentFakes.ConnectedAccountId}:reconcile-expired-refund-pi_late", A<CancellationToken>._))
            .Returns(new StripeRefundResult(true, null));

        var result = await _handler.Handle(new ReconcilePaidBookingCommand("pi_late", null), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.Error, Does.Contain("återbetalas"));
        });
        A.CallTo(() => _stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_late", null, $"{MerchantPaymentFakes.ConnectedAccountId}:reconcile-expired-refund-pi_late", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _mediator.Send(A<CreateBookingCommand>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenPaymentRefunded_FailsWithoutBooking()
    {
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_ref", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 200000, true, ValidMeta()));

        var result = await _handler.Handle(new ReconcilePaidBookingCommand("pi_ref", null), CancellationToken.None);

        Assert.That(result.Successful, Is.False);
        A.CallTo(() => _mediator.Send(A<CreateBookingCommand>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenNotSucceeded_FailsWithoutBooking()
    {
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_2", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("processing", 0, false, ValidMeta()));

        var result = await _handler.Handle(new ReconcilePaidBookingCommand("pi_2", null), CancellationToken.None);

        Assert.That(result.Successful, Is.False);
        A.CallTo(() => _mediator.Send(A<CreateBookingCommand>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenMetadataMissing_FailsWithoutBooking()
    {
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_3", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 200000, false, new Dictionary<string, string>()));

        var result = await _handler.Handle(new ReconcilePaidBookingCommand("pi_3", null), CancellationToken.None);

        Assert.That(result.Successful, Is.False);
        A.CallTo(() => _mediator.Send(A<CreateBookingCommand>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenPaymentIntentCannotBeLoaded_ReturnsExternalDependencyFailure()
    {
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_x", A<CancellationToken>._))
            .Returns((PaymentIntentInfo?)null);

        var result = await _handler.Handle(new ReconcilePaidBookingCommand("pi_x", null), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.ExternalDependency));
        });
    }
}
