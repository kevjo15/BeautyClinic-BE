using Application_Layer.Commands.BookingCommands.CreateBooking;
using Application_Layer.Commands.NotificationCommands.CreateNotification;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Domain_Layer.Common;
using Domain_Layer.Models;
using FakeItEasy;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Test_Layer.TestDoubles;

namespace Test_Layer.BookingTests;

/// <summary>Kort-på-fil-beteendet i bokningsskapandet (Stripe-vakt + kortlagring).</summary>
[TestFixture]
public class CreateBookingCommandHandlerStripeTests
{
    private IBookingRepository _bookingRepository = null!;
    private IApplicationMapper _mapper = null!;
    private IServiceRepository _serviceRepository = null!;
    private IMediator _mediator = null!;
    private INotificationService _notificationService = null!;
    private IConversationRepository _conversationRepository = null!;
    private IUserRepository _userRepository = null!;
    private static readonly Guid ServiceId = Guid.NewGuid();
    private static readonly DateTime Start = Domain_Layer.Common.SwedishTime.Now.AddDays(5).Date.AddHours(12);
    private IPaymentCustomerRepository _paymentCustomers = null!;
    private IStripePaymentService _stripe = null!;
    private ILocationStaffRepository _locationStaffRepository = null!;
    private IEmployeeServiceEligibilityRepository _eligibilityRepository = null!;
    private Application_Layer.Common.IWorkingTimeService _workingTime = null!;
    private IAuditEventWriter _audit = null!;
    private ApplicationTransactionFakeContext _transactionContext = null!;
    private CreateBookingCommandHandler _handler = null!;

    [SetUp]
    public void SetUp()
    {
        _bookingRepository = A.Fake<IBookingRepository>();
        A.CallTo(() => _bookingRepository.GetByPaymentIntentInOrganizationAsync(A<string>._))
            .Returns((BookingModel?)null);
        _mapper = A.Fake<IApplicationMapper>();
        _serviceRepository = A.Fake<IServiceRepository>();
        _mediator = A.Fake<IMediator>();
        _notificationService = A.Fake<INotificationService>();
        _conversationRepository = A.Fake<IConversationRepository>();
        _userRepository = A.Fake<IUserRepository>();
        _stripe = A.Fake<IStripePaymentService>();
        _paymentCustomers = A.Fake<IPaymentCustomerRepository>();
        A.CallTo(() => _paymentCustomers.GetForUserAsync("user-1"))
            .Returns(new Domain_Layer.Models.SaaS.PaymentCustomerModel { UserId = "user-1", StripeCustomerId = "cus_owner" });
        A.CallTo(() => _stripe.GetSetupIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "seti_verified", A<CancellationToken>._))
            .Returns(new SetupIntentInfo("succeeded", "cus_owner", "pm_123", new CardDetails("visa", "4242")));
        _locationStaffRepository = A.Fake<ILocationStaffRepository>();
        A.CallTo(() => _locationStaffRepository.IsActiveEmployeeAsync(A<string>._)).Returns(true);
        _eligibilityRepository = A.Fake<IEmployeeServiceEligibilityRepository>();
        A.CallTo(() => _eligibilityRepository.IsEligibleAsync(A<string>._, A<Guid>._)).Returns(true);
        _workingTime = A.Fake<IWorkingTimeService>();
        A.CallTo(() => _workingTime.IsWithinWorkingTimeAsync(A<string>._, A<DateTime>._, A<DateTime>._))
            .Returns(true);
        _audit = A.Fake<IAuditEventWriter>();
        _transactionContext = ApplicationTransactionFakes.CreateContext();

        _handler = new CreateBookingCommandHandler(
            _bookingRepository, _mapper, _serviceRepository, _mediator,
            _notificationService, _conversationRepository, _userRepository, _stripe,
            _locationStaffRepository, _eligibilityRepository, _workingTime, _audit,
            _transactionContext.Manager, NullLogger<CreateBookingCommandHandler>.Instance, MerchantPaymentFakes.Connected(), Test_Layer.TestDoubles.BookingReviewFakes.Accessor(), _paymentCustomers);

        // Standard: en giltig tjänst och en mappad bokning utan tilldelad personal
        // (så ingen konversation skapas), och konfliktfri insättning.
        A.CallTo(() => _serviceRepository.GetServiceByIdAsync(A<Guid>._))
            .Returns(new ServiceModel { Id = ServiceId, Name = "Botox Panna", Price = 2000m, Duration = TimeSpan.FromMinutes(30) });
        A.CallTo(() => _mapper.ToBookingModel(A<CreateBookingDTO>._))
            .ReturnsLazily(() => new BookingModel
            {
                UserId = "user-1",
                TenantId = Guid.NewGuid(),
                OrganizationId = Guid.NewGuid(),
                LocationId = Guid.NewGuid(),
            });
        A.CallTo(() => _bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._)).Returns(true);
    }

    private static CreateBookingCommand Command(string? paymentMethodId) => new(new CreateBookingDTO
    {
        UserId = "user-1",
        ServiceId = ServiceId,
        StartTime = Start,
        EndTime = Start.AddMinutes(30),
        EmployeeId = "", // ingen personal → ingen konversation
        PaymentMethodId = paymentMethodId,
        SetupIntentId = "seti_verified",
    });

    private static Dictionary<string, string> ValidMetadata() => new()
    {
        ["userId"] = "user-1", ["serviceId"] = ServiceId.ToString(), ["employeeId"] = "",
        ["startTime"] = Start.ToString("o"), ["endTime"] = Start.AddMinutes(30).ToString("o")
    };

    [Test]
    public async Task Payment_owned_by_another_customer_cannot_create_or_trigger_refund()
    {
        var metadata = ValidMetadata(); metadata["userId"] = "other-customer";
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_foreign", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 200000, false, metadata));
        var result = await _handler.Handle(OnlineCommand("pi_foreign"), CancellationToken.None);
        Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.Forbidden));
        A.CallTo(() => _bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._)).MustNotHaveHappened();
        A.CallTo(() => _stripe.RefundAsync(A<string>._, A<string>._, A<long?>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [TestCase("cus_other", "pm_123")]
    [TestCase("cus_owner", "pm_other")]
    public async Task Saved_card_requires_setup_for_this_customer_and_payment_method(string customer, string paymentMethod)
    {
        A.CallTo(() => _stripe.GetSetupIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "seti_verified", A<CancellationToken>._))
            .Returns(new SetupIntentInfo("succeeded", customer, paymentMethod, new CardDetails("visa", "4242")));
        var result = await _handler.Handle(Command("pm_123"), CancellationToken.None);
        Assert.That(result.Successful, Is.False);
        A.CallTo(() => _bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Client_duration_is_replaced_with_service_duration()
    {
        var command = Command(null); command.Booking.EndTime = Start.AddMinutes(1);
        BookingModel? saved = null;
        A.CallTo(() => _bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._)).Invokes((BookingModel booking) => saved = booking).Returns(true);
        var result = await _handler.Handle(command, CancellationToken.None);
        Assert.That(result.Successful, Is.True);
        Assert.That(saved!.EndTime, Is.EqualTo(Start.AddMinutes(30)));
    }

    [Test]
    public async Task Paid_booking_refunds_when_service_was_withdrawn()
    {
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_withdrawn", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 200000, false, ValidMetadata()));
        A.CallTo(() => _serviceRepository.GetServiceByIdAsync(ServiceId)).Returns((ServiceModel?)null);
        A.CallTo(() => _stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_withdrawn", null, A<string>._, A<CancellationToken>._))
            .Returns(new StripeRefundResult(true, null));
        var result = await _handler.Handle(OnlineCommand("pi_withdrawn"), CancellationToken.None);
        Assert.That(result.Error, Does.Contain("återbetalas"));
        A.CallTo(() => _stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_withdrawn", null, A<string>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Handle_WhenStripeConfiguredAndNoCard_FailsWithoutCreatingBooking()
    {
        A.CallTo(() => _stripe.IsConfigured).Returns(true);

        var result = await _handler.Handle(Command(paymentMethodId: null), CancellationToken.None);

        Assert.That(result.Successful, Is.False);
        A.CallTo(() => _bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenStripeConfiguredWithCard_StoresPaymentMethodAndCardDetails()
    {
        A.CallTo(() => _stripe.IsConfigured).Returns(true);
        A.CallTo(() => _stripe.GetCardDetailsAsync(MerchantPaymentFakes.ConnectedAccountId, "pm_123", A<CancellationToken>._))
            .Returns(new CardDetails("visa", "4242"));

        BookingModel? saved = null;
        A.CallTo(() => _bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._))
            .Invokes((BookingModel b) => saved = b)
            .Returns(true);

        var result = await _handler.Handle(Command("pm_123"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True);
            Assert.That(saved!.StripePaymentMethodId, Is.EqualTo("pm_123"));
            Assert.That(saved.CardBrand, Is.EqualTo("visa"));
            Assert.That(saved.CardLast4, Is.EqualTo("4242"));
        });
        A.CallTo(() => _transactionContext.Manager.BeginAsync(
                ApplicationTransactionIsolation.Serializable, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _transactionContext.GetTransaction().CommitAsync(A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Handle_WhenStripeNotConfigured_CreatesBookingWithoutCard()
    {
        A.CallTo(() => _stripe.IsConfigured).Returns(false);

        BookingModel? saved = null;
        A.CallTo(() => _bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._))
            .Invokes((BookingModel b) => saved = b)
            .Returns(true);

        var result = await _handler.Handle(Command(paymentMethodId: null), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True);
            Assert.That(saved!.StripePaymentMethodId, Is.Null);
        });
        A.CallTo(() => _stripe.GetCardDetailsAsync(A<string>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenNotificationFailsAfterCommit_StillReturnsCreatedBooking()
    {
        A.CallTo(() => _stripe.IsConfigured).Returns(false);
        A.CallTo(() => _mediator.Send(
                A<CreateNotificationCommand>._,
                A<CancellationToken>._))
            .Throws(new InvalidOperationException("notification database unavailable"));

        var result = await _handler.Handle(Command(paymentMethodId: null), CancellationToken.None);

        Assert.That(result.Successful, Is.True,
            "en committad bokning får aldrig rapporteras som misslyckad på grund av notifieringen");
        A.CallTo(() => _transactionContext.GetTransaction().CommitAsync(A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    private static CreateBookingCommand OnlineCommand(string paymentIntentId) => new(new CreateBookingDTO
    {
        UserId = "user-1",
        ServiceId = ServiceId,
        StartTime = Start,
        EndTime = Start.AddMinutes(30),
        EmployeeId = "",
        PaymentIntentId = paymentIntentId,
    });

    [Test]
    public async Task Handle_WhenPaidInFullOnline_StoresPaidInFullAndAmount()
    {
        // Service = 2000 kr → full betalning = 200000 öre.
        A.CallTo(() => _stripe.IsConfigured).Returns(true);
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_1", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 200000, false, ValidMetadata()));

        BookingModel? saved = null;
        A.CallTo(() => _bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._))
            .Invokes((BookingModel b) => saved = b).Returns(true);

        var result = await _handler.Handle(OnlineCommand("pi_1"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True);
            Assert.That(saved!.PaymentStatus, Is.EqualTo(PaymentStatus.PaidInFull));
            Assert.That(saved.AmountPaid, Is.EqualTo(2000m));
            Assert.That(saved.StripePaymentIntentId, Is.EqualTo("pi_1"));
        });
    }

    [Test]
    public async Task Handle_WhenPaymentNotSucceeded_FailsWithoutBooking()
    {
        A.CallTo(() => _stripe.IsConfigured).Returns(true);
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_3", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("requires_payment_method", 0, false, ValidMetadata()));

        var result = await _handler.Handle(OnlineCommand("pi_3"), CancellationToken.None);

        Assert.That(result.Successful, Is.False);
        A.CallTo(() => _bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenPaymentIntentAlreadyUsedBySameCustomer_ReturnsExistingBooking()
    {
        // Skydd: samma betalning får inte ge två bokningar (t.ex. omkört Klarna-returflöde).
        A.CallTo(() => _stripe.IsConfigured).Returns(true);
        var existing = new BookingModel { Id = Guid.NewGuid(), UserId = "user-1" };
        A.CallTo(() => _bookingRepository.GetByPaymentIntentInOrganizationAsync("pi_used")).Returns(existing);

        var result = await _handler.Handle(OnlineCommand("pi_used"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True);
            Assert.That(result.Data, Is.SameAs(existing));
        });
        A.CallTo(() => _stripe.GetPaymentIntentAsync(A<string>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
        A.CallTo(() => _bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenSlotTakenAfterOnlinePayment_RefundsAutomatically()
    {
        // Kunden betalade (t.ex. via Klarna-redirect) men tiden hann tas → auto-refund.
        A.CallTo(() => _stripe.IsConfigured).Returns(true);
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_5", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 200000, false, ValidMetadata()));
        A.CallTo(() => _bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._)).Returns(false);
        A.CallTo(() => _stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_5", null, $"{MerchantPaymentFakes.ConnectedAccountId}:booking-rejected-pi_5", A<CancellationToken>._))
            .Returns(new StripeRefundResult(true, null));

        var result = await _handler.Handle(OnlineCommand("pi_5"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.Error, Does.Contain("återbetalas"));
        });
        A.CallTo(() => _stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_5", null, $"{MerchantPaymentFakes.ConnectedAccountId}:booking-rejected-pi_5", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _transactionContext.GetTransaction().RollbackAsync(A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Handle_WhenPaymentRefunded_FailsWithoutBooking()
    {
        // Stripe låter status vara "succeeded" efter refund — flaggan måste stoppa bokning.
        A.CallTo(() => _stripe.IsConfigured).Returns(true);
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_ref", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 200000, true, ValidMetadata()));

        var result = await _handler.Handle(OnlineCommand("pi_ref"), CancellationToken.None);

        Assert.That(result.Successful, Is.False);
        A.CallTo(() => _bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenConflictButSamePaymentAlreadyBooked_DoesNotRefund()
    {
        // Race: returflödet och webhooken tävlar om samma PI. Förloraren får slot-konflikt,
        // men betalningen sitter redan på vinnarens bokning → INGEN refund (annars hade
        // kunden fått både bokning och pengar tillbaka).
        A.CallTo(() => _stripe.IsConfigured).Returns(true);
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_race", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 200000, false, ValidMetadata()));
        // Första kollen passerar, andra (efter konflikt) ser vinnarens bokning.
        var winner = new BookingModel { Id = Guid.NewGuid(), UserId = "user-1" };
        A.CallTo(() => _bookingRepository.GetByPaymentIntentInOrganizationAsync("pi_race"))
            .ReturnsNextFromSequence(null, winner);
        A.CallTo(() => _bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._)).Returns(false);

        var result = await _handler.Handle(OnlineCommand("pi_race"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True);
            Assert.That(result.Data, Is.SameAs(winner));
        });
        A.CallTo(() => _stripe.RefundAsync(A<string>._, A<string>._, A<long?>._, A<string>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenPaidAmountMismatch_Fails()
    {
        // Betalade bara 500 kr men "full" borde vara 2000 → nekas (klienten kan inte manipulera beloppet).
        A.CallTo(() => _stripe.IsConfigured).Returns(true);
        A.CallTo(() => _stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_4", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 50000, false, ValidMetadata()));

        A.CallTo(() => _stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_4", null, $"{MerchantPaymentFakes.ConnectedAccountId}:booking-rejected-pi_4", A<CancellationToken>._))
            .Returns(new StripeRefundResult(true, null));

        var result = await _handler.Handle(OnlineCommand("pi_4"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.Error, Does.Contain("återbetalas"));
        });
        A.CallTo(() => _bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._)).MustNotHaveHappened();
        // Pengar utan bokning får aldrig behållas → beloppsmiss återbetalas automatiskt.
        A.CallTo(() => _stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_4", null, $"{MerchantPaymentFakes.ConnectedAccountId}:booking-rejected-pi_4", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }
}
