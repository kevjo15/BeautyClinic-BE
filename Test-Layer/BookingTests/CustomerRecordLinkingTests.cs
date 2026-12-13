using Microsoft.Extensions.Logging.Abstractions;
using Application_Layer.Commands.BookingCommands.CancelBooking;
using Application_Layer.Commands.CustomerRecordCommands.LinkCustomerRecord;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Application_Layer.Queries.CustomerRecordQueries.GetCustomerRecordLinkStatus;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using FakeItEasy;
using MediatR;

using Test_Layer.TestDoubles;

namespace Test_Layer.BookingTests;

/// <summary>
/// ADR 0022: kontolänkning är uttrycklig, kräver bekräftad e-post och slår
/// aldrig ihop tvetydiga kundposter. Kunden pekar aldrig ut vilken post som
/// ska kopplas — servern matchar på kontots egen adress.
/// </summary>
public sealed class CustomerRecordLinkingTests
{
    private const string UserId = "user-1";
    private const string Email = "gustav@exempel.test";
    private const string NormalizedEmail = "GUSTAV@EXEMPEL.TEST";

    [Test]
    public async Task Unambiguous_match_links_the_record_and_writes_a_pii_free_audit_row()
    {
        var context = new LinkingTestContext();
        var record = context.AddLinkableRecord();

        var result = await context.LinkAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(result.Data!.IsLinked, Is.True);
        });
        A.CallTo(() => context.Customers.TryLinkToUserAsync(record.Id, UserId))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.CustomerRecordLinked &&
                    draft.TargetId == record.Id.ToString() &&
                    draft.Metadata == null)))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Unconfirmed_email_cannot_claim_a_clinic_record()
    {
        var context = new LinkingTestContext();
        context.AddLinkableRecord();
        context.User.EmailConfirmed = false;

        var status = await context.StatusAsync();
        var result = await context.LinkAsync();

        Assert.Multiple(() =>
        {
            Assert.That(status.Data!.RequiresConfirmedEmail, Is.True);
            Assert.That(status.Data.CanLink, Is.False);
            Assert.That(result.Successful, Is.False);
        });
        A.CallTo(() => context.Customers.TryLinkToUserAsync(A<Guid>._, A<string>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task Duplicate_records_are_left_to_the_clinic_instead_of_being_merged()
    {
        var context = new LinkingTestContext();
        context.AddLinkableRecord();
        context.AddLinkableRecord();

        var status = await context.StatusAsync();
        var result = await context.LinkAsync();

        Assert.Multiple(() =>
        {
            Assert.That(status.Data!.RequiresClinicAssistance, Is.True);
            Assert.That(status.Data.CanLink, Is.False);
            Assert.That(result.Successful, Is.False);
            Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.Conflict));
            Assert.That(result.Error, Does.Contain("Kontakta oss"));
        });
        A.CallTo(() => context.Customers.TryLinkToUserAsync(A<Guid>._, A<string>._))
            .MustNotHaveHappened();
        A.CallTo(() => context.Audit.StageMandatory(A<AuditEventDraft>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Already_linked_account_is_reported_as_linked_without_a_second_write()
    {
        var context = new LinkingTestContext();
        A.CallTo(() => context.Customers.GetLinkedRecordAsync(UserId))
            .Returns(new CustomerRecordModel { Id = Guid.NewGuid(), LinkedUserId = UserId });

        var result = await context.LinkAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(result.Data!.IsLinked, Is.True);
        });
        A.CallTo(() => context.Customers.TryLinkToUserAsync(A<Guid>._, A<string>._))
            .MustNotHaveHappened();
        A.CallTo(() => context.Audit.StageMandatory(A<AuditEventDraft>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task A_record_claimed_meanwhile_is_not_taken_over_and_leaves_no_evidence()
    {
        var context = new LinkingTestContext();
        var record = context.AddLinkableRecord();
        A.CallTo(() => context.Customers.TryLinkToUserAsync(record.Id, UserId)).Returns(false);

        var result = await context.LinkAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.Conflict));
        });
        A.CallTo(() => context.Audit.DiscardStaged()).MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Deleted_account_can_never_link()
    {
        var context = new LinkingTestContext();
        context.AddLinkableRecord();
        context.User.IsDeleted = true;

        var result = await context.LinkAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.NotFound));
        });
        A.CallTo(() => context.Customers.TryLinkToUserAsync(A<Guid>._, A<string>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task Linked_customer_can_cancel_the_clinic_owned_booking_but_a_stranger_cannot()
    {
        var recordId = Guid.NewGuid();
        var booking = new BookingModel
        {
            Id = Guid.NewGuid(),
            UserId = null,
            CustomerRecordId = recordId,
            ServiceId = Guid.NewGuid(),
            StartTime = SwedishTime.Now.AddDays(3),
            EndTime = SwedishTime.Now.AddDays(3).AddHours(1),
            Status = BookingStatus.Active,
            Source = BookingSource.GuestOnline,
        };

        var linkedResult = await CancelAsync(booking, UserId, recordId, UserId);
        booking.Status = BookingStatus.Active;
        var strangerResult = await CancelAsync(booking, "stranger", recordId, UserId);

        Assert.Multiple(() =>
        {
            Assert.That(linkedResult.Successful, Is.True, linkedResult.Error);
            Assert.That(strangerResult.Successful, Is.False);
            Assert.That(strangerResult.FailureType, Is.EqualTo(OperationFailureType.NotFound));
        });
    }

    private static async Task<OperationResult> CancelAsync(
        BookingModel booking,
        string requestingUserId,
        Guid recordId,
        string recordOwnerId)
    {
        var bookings = A.Fake<IBookingRepository>();
        var customers = A.Fake<ICustomerRecordRepository>();
        A.CallTo(() => bookings.GetByIdAsync(booking.Id)).Returns(booking);
        A.CallTo(() => customers.GetLinkedRecordAsync(recordOwnerId))
            .Returns(new CustomerRecordModel { Id = recordId, LinkedUserId = recordOwnerId });

        var handler = new CancelBookingCommandHandler(
            bookings, A.Fake<IServiceRepository>(), A.Fake<IMediator>(),
            A.Fake<INotificationService>(), A.Fake<INotificationOutboxRepository>(), NullLogger<CancelBookingCommandHandler>.Instance, A.Fake<IStripePaymentService>(),
            A.Fake<IBookingAuthorizationService>(), A.Fake<IAuditEventWriter>(), customers, MerchantPaymentFakes.Connected(), A.Fake<INotificationRepository>(), Test_Layer.TestDoubles.BookingReviewFakes.MutationLock(), Test_Layer.TestDoubles.ApplicationTransactionFakes.Create());

        return await handler.Handle(
            new CancelBookingCommand(booking.Id, requestingUserId, CanManageBooking: false),
            CancellationToken.None);
    }

    private sealed class LinkingTestContext
    {
        private readonly List<CustomerRecordModel> _linkable = [];

        public LinkingTestContext()
        {
            Customers = A.Fake<ICustomerRecordRepository>();
            Users = A.Fake<IUserRepository>();
            Audit = A.Fake<IAuditEventWriter>();
            User = new UserModel
            {
                Id = UserId,
                Email = Email,
                EmailConfirmed = true,
                FirstName = "Gustav",
                LastName = "Gäst",
            };

            A.CallTo(() => Users.FindByIdAsync(UserId)).ReturnsLazily(() => User);
            A.CallTo(() => Customers.GetLinkedRecordAsync(UserId))
                .Returns((CustomerRecordModel?)null);
            A.CallTo(() => Customers.FindLinkableByNormalizedEmailAsync(NormalizedEmail, A<int>._))
                .ReturnsLazily(() => _linkable.Take(2).ToList());
            A.CallTo(() => Customers.TryLinkToUserAsync(A<Guid>._, A<string>._)).Returns(true);
        }

        public ICustomerRecordRepository Customers { get; }
        public IUserRepository Users { get; }
        public IAuditEventWriter Audit { get; }
        public UserModel User { get; }

        public CustomerRecordModel AddLinkableRecord()
        {
            var record = new CustomerRecordModel
            {
                Id = Guid.NewGuid(),
                FirstName = "Gustav",
                LastName = "Gäst",
                Email = Email,
                NormalizedEmail = NormalizedEmail,
            };
            _linkable.Add(record);
            return record;
        }

        public Task<OperationResult<Application_Layer.DTOs.CustomerRecordLinkStatusDTO>> LinkAsync() =>
            new LinkCustomerRecordCommandHandler(Customers, Users, Audit)
                .Handle(new LinkCustomerRecordCommand(UserId), CancellationToken.None);

        public Task<OperationResult<Application_Layer.DTOs.CustomerRecordLinkStatusDTO>> StatusAsync() =>
            new GetCustomerRecordLinkStatusQueryHandler(Customers, Users)
                .Handle(new GetCustomerRecordLinkStatusQuery(UserId), CancellationToken.None);
    }
}
