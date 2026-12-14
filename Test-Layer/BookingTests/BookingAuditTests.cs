using Application_Layer.Commands.BookingCommands.AssignEmployee;
using Application_Layer.Commands.BookingCommands.CancelBooking;
using Application_Layer.Commands.BookingCommands.MarkBookingNoShow;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using FakeItEasy;
using Test_Layer.TestDoubles;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Test_Layer.BookingTests;

/// <summary>
/// ADR 0011 characterization: booking status/financial transitions stage a
/// mandatory audit row on the same unit of work, denied attempts become
/// best-effort Denied events, and the factory fills every column from
/// server-derived values only.
/// </summary>
[TestFixture]
public class BookingAuditTests
{
    private static BookingModel ActiveFutureBooking(string userId = "user-1") => new()
    {
        Id = Guid.NewGuid(),
        TenantId = Guid.NewGuid(),
        OrganizationId = Guid.NewGuid(),
        LocationId = Guid.NewGuid(),
        UserId = userId,
        ServiceId = Guid.NewGuid(),
        StartTime = SwedishTime.Now.AddDays(1),
        EndTime = SwedishTime.Now.AddDays(1).AddMinutes(30),
        Status = BookingStatus.Active,
    };

    [Test]
    public async Task Cancel_booking_audit_row_carries_server_scope_and_actor()
    {
        var bookingRepository = A.Fake<IBookingRepository>();
        var audit = A.Fake<IAuditEventWriter>();
        var handler = new CancelBookingCommandHandler(
            bookingRepository, A.Fake<IServiceRepository>(), A.Fake<IMediator>(),
            A.Fake<INotificationService>(), A.Fake<INotificationOutboxRepository>(), NullLogger<CancelBookingCommandHandler>.Instance, A.Fake<IStripePaymentService>(),
            A.Fake<IBookingAuthorizationService>(), audit,
            A.Fake<ICustomerRecordRepository>(), MerchantPaymentFakes.Connected(), A.Fake<INotificationRepository>(), Test_Layer.TestDoubles.BookingReviewFakes.MutationLock(), Test_Layer.TestDoubles.ApplicationTransactionFakes.Create());

        var booking = ActiveFutureBooking();
        A.CallTo(() => bookingRepository.GetByIdAsync(booking.Id)).Returns(booking);

        AuditEventDraft? staged = null;
        A.CallTo(() => audit.StageMandatory(A<AuditEventDraft>._))
            .Invokes((AuditEventDraft draft) => staged = draft);

        var result = await handler.Handle(
            new CancelBookingCommand(booking.Id, "staff-1", CanManageBooking: true),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(staged, Is.Not.Null);
            Assert.That(staged!.Action, Is.EqualTo(AuditActions.BookingCancelled));
            Assert.That(staged.TargetType, Is.EqualTo(AuditTargetTypes.Booking));
            Assert.That(staged.TargetId, Is.EqualTo(booking.Id.ToString()));
            Assert.That(staged.Outcome, Is.EqualTo(AuditOutcome.Success));
            Assert.That(staged.IncludeLocation, Is.True);
        });

        // Staging måste ske före mutationen så raden följer med i samma SaveChanges.
        A.CallTo(() => audit.StageMandatory(A<AuditEventDraft>._)).MustHaveHappenedOnceExactly()
            .Then(A.CallTo(() => bookingRepository.UpdateAsync(booking)).MustHaveHappenedOnceExactly());

        // Raden som skrivs bär serverscope och serverhärledd aktör — aldrig klientvärden.
        var scope = new ResolvedBusinessScope(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "staff-1", null, null, LocationMembershipRole.Employee);
        var utcNow = DateTime.UtcNow;
        var row = AuditEventFactory.Create(staged!, scope, overrideActor: null, utcNow, "trace-1");

        Assert.Multiple(() =>
        {
            Assert.That(row.TenantId, Is.EqualTo(scope.TenantId));
            Assert.That(row.OrganizationId, Is.EqualTo(scope.OrganizationId));
            Assert.That(row.LocationId, Is.EqualTo(scope.LocationId));
            Assert.That(row.ActorType, Is.EqualTo(AuditActorType.User));
            Assert.That(row.ActorId, Is.EqualTo("staff-1"));
            Assert.That(row.OccurredAtUtc, Is.EqualTo(utcNow));
            Assert.That(row.CorrelationId, Is.EqualTo("trace-1"));
            Assert.That(row.Outcome, Is.EqualTo(AuditOutcome.Success));
        });
    }

    [Test]
    public void Assign_employee_denied_without_membership_writes_denied_audit_and_no_booking_change()
    {
        var bookingRepository = A.Fake<IBookingRepository>();
        var conversationRepository = A.Fake<IConversationRepository>();
        var authorization = A.Fake<IBookingAuthorizationService>();
        var audit = A.Fake<IAuditEventWriter>();
        var handler = new AssignEmployeeCommandHandler(
            bookingRepository, conversationRepository, A.Fake<Application_Layer.Mapping.IApplicationMapper>(),
            authorization, A.Fake<ILocationStaffRepository>(),
            A.Fake<IEmployeeServiceEligibilityRepository>(),
            A.Fake<Application_Layer.Common.IWorkingTimeService>(), audit,
            ApplicationTransactionFakes.Create(), Test_Layer.TestDoubles.BookingReviewFakes.MutationLock());

        A.CallTo(() => authorization.EnsureCanManageBookings())
            .Throws(new BusinessAccessDeniedException("no membership"));

        var command = new AssignEmployeeCommand
        {
            BookingId = Guid.NewGuid(),
            EmployeeId = "employee-1"
        };

        Assert.ThrowsAsync<BusinessAccessDeniedException>(
            () => handler.Handle(command, CancellationToken.None));

        A.CallTo(() => audit.AppendBestEffortAsync(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.BookingEmployeeAssigned &&
                    draft.TargetId == command.BookingId.ToString() &&
                    draft.Outcome == AuditOutcome.Denied),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => audit.StageMandatory(A<AuditEventDraft>._)).MustNotHaveHappened();
        A.CallTo(() => bookingRepository.UpdateAsync(A<BookingModel>._)).MustNotHaveHappened();
        A.CallTo(() => conversationRepository.CreateAsync(A<ConversationModel>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task No_show_charge_retry_after_failed_persistence_reuses_idempotency_key_and_single_charge()
    {
        var bookingRepository = A.Fake<IBookingRepository>();
        var userRepository = A.Fake<IUserRepository>();
        var stripe = A.Fake<IStripePaymentService>();
        var audit = A.Fake<IAuditEventWriter>();
        var paymentCustomers = A.Fake<IPaymentCustomerRepository>();
        A.CallTo(() => paymentCustomers.GetForUserAsync("user-1"))
            .Returns(new PaymentCustomerModel { UserId = "user-1", StripeCustomerId = "cus_123" });
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Stripe:NoShowFeeAmount"] = "200",
            ["Stripe:Currency"] = "sek",
        }).Build();
        var handler = new MarkBookingNoShowCommandHandler(
            bookingRepository, userRepository, A.Fake<IServiceRepository>(), stripe,
            A.Fake<IMediator>(), A.Fake<INotificationService>(), A.Fake<INotificationOutboxRepository>(), config,
            NullLogger<MarkBookingNoShowCommandHandler>.Instance,
            A.Fake<IBookingAuthorizationService>(), audit, MerchantPaymentFakes.Connected(), paymentCustomers, A.Fake<INotificationRepository>(), Test_Layer.TestDoubles.BookingReviewFakes.MutationLock(), Test_Layer.TestDoubles.ApplicationTransactionFakes.Create());

        var bookingId = Guid.NewGuid();
        A.CallTo(() => bookingRepository.GetByIdAsync(bookingId)).ReturnsLazily(() => new BookingModel
        {
            Id = bookingId,
            TenantId = Guid.NewGuid(),
            OrganizationId = Guid.NewGuid(),
            LocationId = Guid.NewGuid(),
            UserId = "user-1",
            ServiceId = Guid.NewGuid(),
            StartTime = SwedishTime.Now.AddHours(-2),
            EndTime = SwedishTime.Now.AddHours(-1),
            Status = BookingStatus.Active,
            StripePaymentMethodId = "pm_123",
        });
        A.CallTo(() => stripe.IsConfigured).Returns(true);
        A.CallTo(() => stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_1", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 20000, false, new Dictionary<string, string>()));
        A.CallTo(() => userRepository.FindByIdAsync("user-1"))
            .Returns(new UserModel { Id = "user-1", StripeCustomerId = "cus_123" });

        var usedIdempotencyKeys = new List<string?>();
        A.CallTo(() => stripe.ChargeOffSessionAsync(
            MerchantPaymentFakes.ConnectedAccountId,
                A<string>._, A<string>._, A<long>._, A<string>._, A<string>._,
                A<IDictionary<string, string>>._, A<string>._, A<CancellationToken>._))
            .Invokes(call => usedIdempotencyKeys.Add(call.GetArgument<string>(7)))
            .Returns(new StripeChargeResult(true, "pi_1", "succeeded", null));

        // Första försöket: audit+status kan inte persisteras → hela operationen faller.
        A.CallTo(() => bookingRepository.UpdateAsync(A<BookingModel>._))
            .Throws(new InvalidOperationException("audit/status insert failed")).Once();

        Assert.ThrowsAsync<InvalidOperationException>(
            () => handler.Handle(new MarkBookingNoShowCommand(bookingId), CancellationToken.None));

        // Personalen försöker igen; debiteringen körs om med SAMMA idempotency-nyckel,
        // så Stripe deduplicerar och kunden debiteras bara en gång.
        var retry = await handler.Handle(new MarkBookingNoShowCommand(bookingId), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(retry.Successful, Is.True, retry.Error);
            Assert.That(usedIdempotencyKeys, Has.Count.EqualTo(2));
            Assert.That(usedIdempotencyKeys[0],
                Is.EqualTo($"{MerchantPaymentFakes.ConnectedAccountId}:noshow-{bookingId}"));
            Assert.That(usedIdempotencyKeys[1], Is.EqualTo(usedIdempotencyKeys[0]),
                "retryn måste återanvända exakt samma idempotency-nyckel");
        });
        A.CallTo(() => audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.BookingMarkedNoShow &&
                    draft.Outcome == AuditOutcome.Success)))
            .MustHaveHappenedTwiceExactly();
    }

    [Test]
    public void Webhook_reconciliation_audit_actor_is_integration_not_user()
    {
        var actorContext = new AuditActorContext();
        actorContext.UseIntegrationActor(AuditIntegrations.StripeWebhook);

        var draft = new AuditEventDraft(
            AuditActions.BookingCreated, AuditTargetTypes.Booking,
            Guid.NewGuid().ToString(), AuditOutcome.Success, IncludeLocation: true);
        var scopeWithoutUser = new ResolvedBusinessScope(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            UserId: null, null, null, null);

        var row = AuditEventFactory.Create(
            draft, scopeWithoutUser, actorContext.OverrideActor, DateTime.UtcNow, null);

        Assert.Multiple(() =>
        {
            Assert.That(row.ActorType, Is.EqualTo(AuditActorType.Integration));
            Assert.That(row.ActorId, Is.EqualTo(AuditIntegrations.StripeWebhook));
        });

        // Överskrivningen är write-once och vinner även över ett användarscope —
        // en integration får aldrig maskeras som en användare eller tvärtom.
        var scopeWithUser = scopeWithoutUser with { UserId = "user-1" };
        var overriddenRow = AuditEventFactory.Create(
            draft, scopeWithUser, actorContext.OverrideActor, DateTime.UtcNow, null);

        Assert.Multiple(() =>
        {
            Assert.That(overriddenRow.ActorType, Is.EqualTo(AuditActorType.Integration));
            Assert.That(
                () => actorContext.UseIntegrationActor("someone-else"),
                Throws.InvalidOperationException);
        });
    }

    [Test]
    public void System_execution_without_user_is_recorded_as_system_actor_without_manufactured_id()
    {
        var draft = new AuditEventDraft(
            AuditActions.BookingCancelled, AuditTargetTypes.Booking,
            Guid.NewGuid().ToString(), AuditOutcome.Success);
        var systemScope = new ResolvedBusinessScope(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            UserId: null, null, null, null);

        var row = AuditEventFactory.Create(draft, systemScope, overrideActor: null, DateTime.UtcNow, null);

        Assert.Multiple(() =>
        {
            Assert.That(row.ActorType, Is.EqualTo(AuditActorType.System));
            Assert.That(row.ActorId, Is.Null);
            Assert.That(row.LocationId, Is.Null, "utan IncludeLocation ska ingen location sättas");
            Assert.That(row.TenantId, Is.EqualTo(systemScope.TenantId));
        });
    }
}
