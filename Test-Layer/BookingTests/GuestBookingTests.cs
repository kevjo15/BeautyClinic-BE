using Application_Layer.Commands.GuestBookingCommands.CancelManagedBooking;
using Application_Layer.Commands.GuestBookingCommands.CreateGuestBooking;
using Application_Layer.Commands.GuestBookingCommands.RescheduleManagedBooking;
using Application_Layer.Commands.GuestBookingCommands.StartGuestBookingSession;
using Application_Layer.Commands.GuestBookingCommands.VerifyGuestBookingSession;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Queries.GuestBookingQueries.GetManagedBooking;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using FakeItEasy;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Test_Layer.TestDoubles;

namespace Test_Layer.BookingTests;

/// <summary>
/// ADR 0022. Bevisar att gästbokningen aldrig skapar en Identity, att koden och
/// hanteringstoken bara lagras hashade, att verifieringen inte reserverar tiden
/// och att ett rått boknings-ID inte ger behörighet.
/// </summary>
public sealed class GuestBookingTests
{
    private static readonly Guid ServiceId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private const string EmployeeId = "employee-1";

    /// <summary>Alla strängvärden som faktiskt persisteras på sessionen.</summary>
    private static IReadOnlyList<string> PlainTextValues(GuestBookingSessionModel session) =>
        typeof(GuestBookingSessionModel).GetProperties()
            .Where(property => property.PropertyType == typeof(string))
            .Select(property => property.GetValue(session) as string)
            .Where(value => value is not null)
            .Select(value => value!)
            .ToList();

    [Test]
    public async Task Starting_a_session_stores_only_a_hashed_code_and_never_returns_it()
    {
        var context = new GuestBookingTestContext();
        var result = await context.StartAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(context.SavedSession, Is.Not.Null);
            Assert.That(context.SavedSession!.CodeHash, Is.EqualTo($"hash:{context.SentCode}"));
            Assert.That(PlainTextValues(context.SavedSession), Does.Not.Contain(context.SentCode),
                "Ingen kolumn på sessionen får bära koden i klartext.");
            Assert.That(context.SavedSession.VerifiedAtUtc, Is.Null);
            Assert.That(context.SavedSession.ConsumedAtUtc, Is.Null);
            Assert.That(result.Data!.MaskedEmail, Is.EqualTo("g***@exempel.test"));
            Assert.That(result.Data.AttemptsRemaining,
                Is.EqualTo(GuestBookingPolicy.MaxVerificationAttempts));
        });

        // Ingen bokning får finnas: verifieringen håller inte tiden.
        A.CallTo(() => context.Bookings.TryAddIfNoConflictAsync(A<BookingModel>._))
            .MustNotHaveHappened();
        A.CallTo(() => context.Audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.GuestSessionStarted &&
                    draft.TargetId == context.SavedSession!.Id.ToString() &&
                    draft.Metadata != null &&
                    !draft.Metadata.Contains("exempel.test") &&
                    !draft.Metadata.Contains("Gustav"))))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Mobile_number_is_required_but_never_treated_as_verified()
    {
        var missing = new GuestBookingTestContext();
        var result = await missing.StartAsync(phoneNumber: null);

        var nonsense = new GuestBookingTestContext();
        var nonsenseResult = await nonsense.StartAsync(phoneNumber: "12");

        var valid = new GuestBookingTestContext();
        var validResult = await valid.StartAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.Error, Does.Contain("mobilnummer"));
            Assert.That(nonsenseResult.Successful, Is.False);
            Assert.That(validResult.Successful, Is.True, validResult.Error);

            // Numret sparas normaliserat men bevisas aldrig — bara e-posten
            // verifieras, så inget fält får antyda att numret är bekräftat.
            Assert.That(valid.SavedSession!.NormalizedPhoneNumber, Is.EqualTo("0701234567"));
            Assert.That(valid.SavedSession.VerifiedAtUtc, Is.Null);
        });
        Assert.That(missing.SavedSession, Is.Null, "Ingen session ska sparas utan nummer.");
    }

    [Test]
    public async Task Ineligible_employee_is_reported_exactly_like_an_unknown_employee()
    {
        var eligible = new GuestBookingTestContext();
        var ineligible = new GuestBookingTestContext();
        A.CallTo(() => ineligible.Eligibility.IsEligibleAsync(EmployeeId, ServiceId)).Returns(false);
        var unknown = new GuestBookingTestContext();
        A.CallTo(() => unknown.Staff.IsActiveEmployeeAsync(EmployeeId)).Returns(false);

        var eligibleResult = await eligible.StartAsync();
        var ineligibleResult = await ineligible.StartAsync();
        var unknownResult = await unknown.StartAsync();

        Assert.Multiple(() =>
        {
            Assert.That(eligibleResult.Successful, Is.True, eligibleResult.Error);
            Assert.That(ineligibleResult.Successful, Is.False);
            Assert.That(ineligibleResult.Error, Is.EqualTo(unknownResult.Error));
            Assert.That(ineligibleResult.FailureType, Is.EqualTo(unknownResult.FailureType));
        });
    }

    [Test]
    public async Task Wrong_code_counts_an_attempt_and_the_fifth_failure_locks_the_session()
    {
        var context = new GuestBookingTestContext();
        await context.StartAsync();
        var session = context.SavedSession!;

        OperationResult<GuestVerificationResultDTO>? last = null;
        for (var attempt = 1; attempt <= GuestBookingPolicy.MaxVerificationAttempts; attempt++)
        {
            last = await context.VerifyAsync("000000");
            Assert.That(session.AttemptCount, Is.EqualTo(attempt));
        }

        Assert.Multiple(() =>
        {
            Assert.That(last!.Successful, Is.False);
            Assert.That(last.Error, Does.Contain("För många försök"));
            Assert.That(session.VerifiedAtUtc, Is.Null);
        });

        // Även rätt kod är värdelös efter spärren.
        var afterLock = await context.VerifyAsync(context.SentCode!);
        Assert.Multiple(() =>
        {
            Assert.That(afterLock.Successful, Is.False);
            Assert.That(session.VerifiedAtUtc, Is.Null);
        });
        A.CallTo(() => context.Audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.GuestVerificationFailed &&
                    draft.Outcome == AuditOutcome.Denied)))
            .MustHaveHappened(GuestBookingPolicy.MaxVerificationAttempts, Times.Exactly);
    }

    [Test]
    public async Task Expired_code_cannot_verify_even_when_the_digits_are_correct()
    {
        var context = new GuestBookingTestContext();
        await context.StartAsync();
        context.SavedSession!.CodeExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);

        var result = await context.VerifyAsync(context.SentCode!);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.Error, Does.Contain("gått ut"));
            Assert.That(context.SavedSession.VerifiedAtUtc, Is.Null);
        });
    }

    [Test]
    public async Task Booking_requires_a_verified_session()
    {
        var context = new GuestBookingTestContext();
        await context.StartAsync();

        var result = await context.BookAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.Error, Does.Contain("Bekräfta"));
        });
        A.CallTo(() => context.Bookings.TryAddIfNoConflictAsync(A<BookingModel>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task Verified_guest_booking_creates_no_identity_and_owns_the_booking_by_customer_record()
    {
        var context = new GuestBookingTestContext();
        await context.StartAsync();
        await context.VerifyAsync(context.SentCode!);

        var result = await context.BookAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(context.CreatedBooking, Is.Not.Null);
            Assert.That(context.CreatedBooking!.UserId, Is.Null);
            Assert.That(context.CreatedBooking.CustomerRecordId, Is.Not.Null);
            Assert.That(context.CreatedBooking.Source, Is.EqualTo(BookingSource.GuestOnline));
            Assert.That(context.CreatedBooking.PaymentStatus, Is.EqualTo(PaymentStatus.None));
            Assert.That(context.CreatedBooking.AmountPaid, Is.Zero);
            Assert.That(context.StagedCustomer, Is.Not.Null);
            Assert.That(context.StagedCustomer!.LinkedUserId, Is.Null);
            Assert.That(context.StagedGrant, Is.Not.Null);
        });
    }

    [Test]
    public async Task Management_token_is_only_stored_hashed_and_never_returned_in_the_response()
    {
        var context = new GuestBookingTestContext();
        await context.StartAsync();
        await context.VerifyAsync(context.SentCode!);

        var result = await context.BookAsync();
        var emailedToken = context.SentManagementToken;

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(emailedToken, Is.Not.Null.And.Not.Empty);
            Assert.That(context.StagedGrant!.TokenHash, Is.EqualTo($"hash:{emailedToken}"));
            Assert.That(result.Data!.ManagementLinkSent, Is.True);
        });

        // Svaret exponerar varken token eller interna identiteter.
        var serialized = System.Text.Json.JsonSerializer.Serialize(result.Data);
        Assert.Multiple(() =>
        {
            Assert.That(serialized, Does.Not.Contain(emailedToken!));
            Assert.That(serialized, Does.Not.Contain(context.CreatedBooking!.Id.ToString()));
            Assert.That(serialized, Does.Not.Contain("exempel.test"));
        });
    }

    [Test]
    public async Task Ambiguous_contact_match_creates_a_new_record_instead_of_guessing()
    {
        var context = new GuestBookingTestContext();
        A.CallTo(() => context.Customers.FindActiveByNormalizedEmailAsync(
                "GUSTAV@EXEMPEL.TEST", 2))
            .Returns(new List<CustomerRecordModel>
            {
                new() { Id = Guid.NewGuid(), FirstName = "Gustav", LastName = "A" },
                new() { Id = Guid.NewGuid(), FirstName = "Gustav", LastName = "B" },
            });
        await context.StartAsync();
        await context.VerifyAsync(context.SentCode!);

        var result = await context.BookAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(context.StagedCustomer, Is.Not.Null, "En ny post ska skapas vid dubbletter.");
            Assert.That(context.CreatedBooking!.CustomerRecordId,
                Is.EqualTo(context.StagedCustomer!.Id));
        });
    }

    [Test]
    public async Task Single_contact_match_reuses_the_existing_customer_record()
    {
        var context = new GuestBookingTestContext();
        var existing = new CustomerRecordModel
        {
            Id = Guid.NewGuid(),
            FirstName = "Gustav",
            LastName = "Gäst",
        };
        A.CallTo(() => context.Customers.FindActiveByNormalizedEmailAsync(
                "GUSTAV@EXEMPEL.TEST", 2))
            .Returns(new List<CustomerRecordModel> { existing });
        await context.StartAsync();
        await context.VerifyAsync(context.SentCode!);

        var result = await context.BookAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(context.StagedCustomer, Is.Null, "Ingen dubblettpost ska skapas.");
            Assert.That(context.CreatedBooking!.CustomerRecordId, Is.EqualTo(existing.Id));
        });
    }

    [Test]
    public async Task Lost_slot_at_final_commit_rolls_back_and_discards_the_staged_audit()
    {
        var context = new GuestBookingTestContext();
        A.CallTo(() => context.Bookings.TryAddIfNoConflictAsync(A<BookingModel>._)).Returns(false);
        await context.StartAsync();
        await context.VerifyAsync(context.SentCode!);

        var result = await context.BookAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.Conflict));
        });
        A.CallTo(() => context.Audit.DiscardStaged()).MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Transaction.RollbackAsync(A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Transaction.CommitAsync(A<CancellationToken>._))
            .MustNotHaveHappened();
        Assert.That(context.SentManagementToken, Is.Null, "Ingen länk får skickas för en förlorad tid.");
    }

    [Test]
    public async Task Booking_twice_with_the_same_session_does_not_create_a_second_booking()
    {
        var context = new GuestBookingTestContext();
        await context.StartAsync();
        await context.VerifyAsync(context.SentCode!);

        var first = await context.BookAsync();
        var second = await context.BookAsync();

        Assert.Multiple(() =>
        {
            Assert.That(first.Successful, Is.True, first.Error);
            Assert.That(second.Successful, Is.True, second.Error);
        });
        A.CallTo(() => context.Bookings.TryAddIfNoConflictAsync(A<BookingModel>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Unknown_management_token_is_denied_and_audited_without_the_secret()
    {
        var context = new GuestBookingTestContext();
        var read = await context.ReadManagedAsync("not-a-real-token");
        var cancel = await context.CancelManagedAsync("not-a-real-token");

        Assert.Multiple(() =>
        {
            Assert.That(read.Successful, Is.False);
            Assert.That(read.FailureType, Is.EqualTo(OperationFailureType.NotFound));
            Assert.That(cancel.Successful, Is.False);
            Assert.That(cancel.Error, Is.EqualTo(read.Error));
        });
        A.CallTo(() => context.Audit.AppendBestEffortAsync(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.BookingManagementAccessDenied &&
                    draft.Outcome == AuditOutcome.Denied &&
                    !draft.TargetId.Contains("not-a-real-token")),
                A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly();
    }

    [Test]
    public async Task Valid_token_reads_the_booking_without_exposing_customer_or_payment_data()
    {
        var context = new GuestBookingTestContext();
        await context.StartAsync();
        await context.VerifyAsync(context.SentCode!);
        await context.BookAsync();
        context.PublishGrant();

        var result = await context.ReadManagedAsync(context.SentManagementToken!);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(result.Data!.ServiceName, Is.EqualTo("Klippning"));
            Assert.That(result.Data.Price, Is.EqualTo(600m));
            Assert.That(result.Data.CanCancel, Is.True);
        });

        var serialized = System.Text.Json.JsonSerializer.Serialize(result.Data);
        Assert.Multiple(() =>
        {
            Assert.That(serialized, Does.Not.Contain("exempel.test"));
            Assert.That(serialized, Does.Not.Contain(context.CreatedBooking!.Id.ToString()));
            Assert.That(serialized, Does.Not.Contain(EmployeeId));
        });
    }

    [Test]
    public async Task Valid_token_cancels_its_own_booking_and_records_a_mandatory_audit_row()
    {
        var context = new GuestBookingTestContext();
        await context.StartAsync();
        await context.VerifyAsync(context.SentCode!);
        await context.BookAsync();
        context.PublishGrant();

        var result = await context.CancelManagedAsync(context.SentManagementToken!);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(context.CreatedBooking!.Status, Is.EqualTo(BookingStatus.Cancelled));
        });
        A.CallTo(() => context.Audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.BookingCancelled &&
                    draft.TargetId == context.CreatedBooking!.Id.ToString())))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public void Guest_session_does_not_constrain_service_administration()
    {
        using var context = new ElsaBeautyDbContext(
            new DbContextOptionsBuilder<ElsaBeautyDbContext>()
                .UseSqlServer("Server=model-only;Database=model-only;")
                .Options);

        var sessionForeignKeys = context.Model
            .FindEntityType(typeof(GuestBookingSessionModel))!
            .GetForeignKeys()
            .Select(key => key.PrincipalEntityType.ClrType)
            .ToList();

        // En påbörjad verifiering är ett utkast. Skulle den referera behandlingen
        // med en främmande nyckel skulle en övergiven session kunna blockera att
        // en behandling tas bort — sessionerna gallras inte i denna version.
        Assert.Multiple(() =>
        {
            Assert.That(sessionForeignKeys, Does.Not.Contain(typeof(ServiceModel)));
            Assert.That(sessionForeignKeys, Does.Contain(typeof(LocationModel)),
                "Scope måste däremot peka på en verklig plats.");
        });
    }

    [Test]
    public async Task Rescheduling_keeps_the_current_time_when_the_new_one_is_taken()
    {
        var context = new GuestBookingTestContext();
        await context.StartAsync();
        await context.VerifyAsync(context.SentCode!);
        await context.BookAsync();
        context.PublishGrant();

        var originalStart = context.CreatedBooking!.StartTime;
        var newStart = originalStart.AddDays(1);
        A.CallTo(() => context.Bookings.HasConflictAsync(
                context.CreatedBooking.Id, EmployeeId, A<DateTime>._, A<DateTime>._))
            .Returns(true);

        var result = await context.RescheduleAsync(newStart);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.Conflict));
            Assert.That(result.Error, Does.Contain("din nuvarande tid är kvar"));
            Assert.That(context.CreatedBooking.StartTime, Is.EqualTo(originalStart),
                "Den gamla tiden får inte släppas när den nya inte gick att ta.");
        });
        A.CallTo(() => context.Transaction.RollbackAsync(A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Rescheduling_moves_the_time_and_re_arms_the_reminder()
    {
        var context = new GuestBookingTestContext();
        await context.StartAsync();
        await context.VerifyAsync(context.SentCode!);
        await context.BookAsync();
        context.PublishGrant();
        context.CreatedBooking!.ReminderSentAt = DateTime.UtcNow;

        var newStart = context.CreatedBooking.StartTime.AddDays(1);
        var result = await context.RescheduleAsync(newStart);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(context.CreatedBooking.StartTime, Is.EqualTo(newStart));
            Assert.That(context.CreatedBooking.EndTime, Is.EqualTo(newStart.AddHours(1)));
            Assert.That(context.CreatedBooking.ReminderSentAt, Is.Null,
                "En flyttad tid ska påminnas på nytt.");
            Assert.That(result.Data!.StartTime, Is.EqualTo(newStart));
        });
        A.CallTo(() => context.Audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.BookingUpdated &&
                    draft.TargetId == context.CreatedBooking!.Id.ToString())))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Rescheduling_a_started_visit_or_an_unknown_token_is_refused()
    {
        var context = new GuestBookingTestContext();
        await context.StartAsync();
        await context.VerifyAsync(context.SentCode!);
        await context.BookAsync();
        context.PublishGrant();

        var unknownToken = await context.RescheduleAsync(
            context.CreatedBooking!.StartTime.AddDays(1), token: "not-a-real-token");

        context.CreatedBooking.StartTime = SwedishTime.Now.AddMinutes(-5);
        var started = await context.RescheduleAsync(SwedishTime.Now.AddDays(2));

        Assert.Multiple(() =>
        {
            Assert.That(unknownToken.Successful, Is.False);
            Assert.That(unknownToken.FailureType, Is.EqualTo(OperationFailureType.NotFound));
            Assert.That(started.Successful, Is.False);
            Assert.That(started.Error, Does.Contain("går inte längre att ändra"));
        });
    }

    [Test]
    public async Task Calendar_file_describes_the_visit_and_marks_a_cancelled_one_as_cancelled()
    {
        var booking = new BookingModel
        {
            Id = Guid.NewGuid(),
            StartTime = new DateTime(2026, 8, 10, 10, 0, 0, DateTimeKind.Unspecified),
            EndTime = new DateTime(2026, 8, 10, 11, 0, 0, DateTimeKind.Unspecified),
            Status = BookingStatus.Active,
        };

        var active = CalendarInvite.Build(
            booking, "Klippning; med tvätt", "Elsa Klippare", "Elsa Beauty", null);
        booking.Status = BookingStatus.Cancelled;
        var cancelled = CalendarInvite.Build(
            booking, "Klippning", "Elsa Klippare", "Elsa Beauty", null);

        Assert.Multiple(() =>
        {
            Assert.That(active, Does.StartWith("BEGIN:VCALENDAR"));
            Assert.That(active, Does.Contain("STATUS:CONFIRMED"));
            Assert.That(active, Does.Contain($"UID:{booking.Id}@elsabeauty"));

            // Sommartid: 10:00 svensk väggtid är 08:00 UTC.
            Assert.That(active, Does.Contain("DTSTART:20260810T080000Z"));
            Assert.That(active, Does.Contain("DTEND:20260810T090000Z"));

            // Semikolon är ett fältavgränsare i iCalendar och måste escapas.
            Assert.That(active, Does.Contain(@"Klippning\; med tvätt"));

            Assert.That(cancelled, Does.Contain("STATUS:CANCELLED"));
            Assert.That(cancelled, Does.Contain("METHOD:CANCEL"));
            Assert.That(CalendarInvite.FileName(booking), Is.EqualTo("bokning-2026-08-10-1000.ics"));
        });

        // Varje rad måste rymmas i iCalendars gräns på 75 oktetter.
        foreach (var line in active.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.That(System.Text.Encoding.UTF8.GetByteCount(line), Is.LessThanOrEqualTo(75),
                $"För lång rad: {line}");
        }
    }

    [Test]
    public async Task Started_visit_cannot_be_cancelled_through_the_management_link()
    {
        var context = new GuestBookingTestContext();
        await context.StartAsync();
        await context.VerifyAsync(context.SentCode!);
        await context.BookAsync();
        context.PublishGrant();
        context.CreatedBooking!.StartTime = SwedishTime.Now.AddMinutes(-5);

        var result = await context.CancelManagedAsync(context.SentManagementToken!);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(context.CreatedBooking.Status, Is.EqualTo(BookingStatus.Active));
        });
    }
}

/// <summary>
/// Delad uppsättning för gästflödet: en verifierad kedja start → verify → book
/// → manage med samma fejkade beroenden, så varje test kan påverka exakt ett steg.
/// </summary>
internal sealed class GuestBookingTestContext
{
    private static readonly Guid ServiceIdValue = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private const string EmployeeIdValue = "employee-1";

    private readonly ServiceModel _service = new()
    {
        Id = ServiceIdValue,
        Name = "Klippning",
        Price = 600m,
        Duration = TimeSpan.FromMinutes(60),
    };

    private readonly DateTime _startTime = SwedishTime.Now.Date.AddDays(3).AddHours(10);
    private readonly ApplicationTransactionFakeContext _transactions =
        ApplicationTransactionFakes.CreateContext();

    private BookingManagementGrantModel? _publishedGrant;

    public GuestBookingTestContext()
    {
        Sessions = A.Fake<IGuestBookingSessionRepository>();
        Customers = A.Fake<ICustomerRecordRepository>();
        Services = A.Fake<IServiceRepository>();
        Staff = A.Fake<ILocationStaffRepository>();
        Eligibility = A.Fake<IEmployeeServiceEligibilityRepository>();
        WorkingTime = A.Fake<IWorkingTimeService>();
        Bookings = A.Fake<IBookingRepository>();
        Grants = A.Fake<IBookingManagementGrantRepository>();
        Secrets = new DeterministicGuestSecretProtector();
        Email = A.Fake<IGuestBookingEmailService>();
        Outbox = A.Fake<INotificationOutboxRepository>();
        Audit = A.Fake<IAuditEventWriter>();

        A.CallTo(() => Services.GetServiceByIdAsync(ServiceIdValue)).Returns(_service);
        A.CallTo(() => Staff.IsActiveEmployeeAsync(EmployeeIdValue)).Returns(true);
        A.CallTo(() => Staff.GetActiveEmployeesAsync()).Returns(new List<UserModel>
        {
            new() { Id = EmployeeIdValue, FirstName = "Elsa", LastName = "Klippare" },
        });
        A.CallTo(() => Eligibility.IsEligibleAsync(EmployeeIdValue, ServiceIdValue)).Returns(true);
        A.CallTo(() => WorkingTime.IsWithinWorkingTimeAsync(
            EmployeeIdValue, A<DateTime>._, A<DateTime>._)).Returns(true);
        A.CallTo(() => Bookings.TryAddIfNoConflictAsync(A<BookingModel>._)).Returns(true);
        A.CallTo(() => Customers.FindActiveByNormalizedEmailAsync(A<string>._, A<int>._))
            .Returns(new List<CustomerRecordModel>());

        A.CallTo(() => Sessions.AddAsync(A<GuestBookingSessionModel>._))
            .Invokes((GuestBookingSessionModel session) => SavedSession = session);
        A.CallTo(() => Sessions.GetByIdAsync(A<Guid>._))
            .ReturnsLazily((Guid id) => SavedSession?.Id == id ? SavedSession : null);
        A.CallTo(() => Customers.Stage(A<CustomerRecordModel>._))
            .Invokes((CustomerRecordModel customer) => StagedCustomer = customer);
        A.CallTo(() => Grants.Stage(A<BookingManagementGrantModel>._))
            .Invokes((BookingManagementGrantModel grant) => StagedGrant = grant);
        A.CallTo(() => Bookings.TryAddIfNoConflictAsync(A<BookingModel>._))
            .Invokes((BookingModel booking) => CreatedBooking = booking)
            .Returns(true);
        A.CallTo(() => Bookings.GetByIdAsync(A<Guid>._))
            .ReturnsLazily((Guid id) => CreatedBooking?.Id == id ? CreatedBooking : null);
        A.CallTo(() => Grants.FindActiveByTokenHashAsync(A<string>._, A<DateTime>._))
            .ReturnsLazily((string hash, DateTime _) =>
                _publishedGrant is not null &&
                _publishedGrant.TokenHash == hash &&
                CreatedBooking is not null
                    ? (_publishedGrant, CreatedBooking)
                    : ((BookingManagementGrantModel, BookingModel)?)null);

        A.CallTo(() => Email.SendVerificationCodeAsync(
                A<string>._, A<string>._, A<string>._, A<TimeSpan>._, A<CancellationToken>._))
            .Invokes((string _, string _, string code, TimeSpan _, CancellationToken _) =>
                SentCode = code);
        A.CallTo(() => Email.SendBookingConfirmationAsync(
                A<GuestBookingConfirmationEmail>._, A<CancellationToken>._))
            .Invokes((GuestBookingConfirmationEmail confirmation, CancellationToken _) =>
                SentManagementToken = confirmation.ManagementToken);
    }

    public IGuestBookingSessionRepository Sessions { get; }
    public ICustomerRecordRepository Customers { get; }
    public IServiceRepository Services { get; }
    public ILocationStaffRepository Staff { get; }
    public IEmployeeServiceEligibilityRepository Eligibility { get; }
    public IWorkingTimeService WorkingTime { get; }
    public IBookingRepository Bookings { get; }
    public IBookingManagementGrantRepository Grants { get; }
    public IGuestSecretProtector Secrets { get; }
    public IGuestBookingEmailService Email { get; }
    public INotificationOutboxRepository Outbox { get; }
    public IAuditEventWriter Audit { get; }
    public IApplicationTransaction Transaction => _transactions.GetTransaction();

    public GuestBookingSessionModel? SavedSession { get; private set; }
    public CustomerRecordModel? StagedCustomer { get; private set; }
    public BookingManagementGrantModel? StagedGrant { get; private set; }
    public BookingModel? CreatedBooking { get; private set; }
    public string? SentCode { get; private set; }
    public string? SentManagementToken { get; private set; }

    /// <summary>Gör det stagade grantet uppslagsbart, som efter en lyckad commit.</summary>
    public void PublishGrant() => _publishedGrant = StagedGrant;

    public Task<OperationResult<GuestBookingSessionDTO>> StartAsync(
        string? phoneNumber = "070-123 45 67")
    {
        var handler = new StartGuestBookingSessionCommandHandler(
            Services, Staff, Eligibility, WorkingTime, Sessions, Secrets, Email, Audit,
            NullLogger<StartGuestBookingSessionCommandHandler>.Instance);
        return handler.Handle(new StartGuestBookingSessionCommand(
            ServiceIdValue,
            EmployeeIdValue,
            _startTime,
            new GuestContactDTO
            {
                FirstName = "Gustav",
                LastName = "Gäst",
                Email = "gustav@exempel.test",
                PhoneNumber = phoneNumber,
            }), CancellationToken.None);
    }

    public Task<OperationResult<GuestVerificationResultDTO>> VerifyAsync(string code)
    {
        var handler = new VerifyGuestBookingSessionCommandHandler(Sessions, Secrets, Audit);
        return handler.Handle(
            new VerifyGuestBookingSessionCommand(SavedSession!.Id, code), CancellationToken.None);
    }

    public Task<OperationResult<GuestBookingCreatedDTO>> BookAsync()
    {
        var handler = new CreateGuestBookingCommandHandler(
            Sessions, Customers, Services, Staff, Eligibility, WorkingTime, Bookings, Grants,
            Secrets, Email, Outbox, Audit, _transactions.Manager,
            NullLogger<CreateGuestBookingCommandHandler>.Instance);
        return handler.Handle(
            new CreateGuestBookingCommand(SavedSession!.Id), CancellationToken.None);
    }

    public Task<OperationResult<GuestBookingDTO>> ReadManagedAsync(string token)
    {
        var handler = new GetManagedBookingQueryHandler(Grants, Services, Staff, Secrets, Audit);
        return handler.Handle(new GetManagedBookingQuery(token), CancellationToken.None);
    }

    public Task<OperationResult<GuestBookingDTO>> RescheduleAsync(
        DateTime startTime,
        string? token = null)
    {
        var handler = new RescheduleManagedBookingCommandHandler(
            Grants, Bookings, Services, Staff, Eligibility, WorkingTime, Secrets, Audit,
            _transactions.Manager, Test_Layer.TestDoubles.BookingReviewFakes.MutationLock());
        return handler.Handle(
            new RescheduleManagedBookingCommand(token ?? SentManagementToken!, startTime),
            CancellationToken.None);
    }

    public Task<OperationResult> CancelManagedAsync(string token)
    {
        var handler = new CancelManagedBookingCommandHandler(Grants, Bookings, Secrets, Audit, Test_Layer.TestDoubles.BookingReviewFakes.MutationLock(), Test_Layer.TestDoubles.ApplicationTransactionFakes.Create());
        return handler.Handle(new CancelManagedBookingCommand(token), CancellationToken.None);
    }
}

/// <summary>
/// Deterministisk ersättare för den riktiga peppern. Hashen är avsiktligt
/// igenkännbar i assertions, men flödet ska ändå aldrig visa klartexten.
/// </summary>
internal sealed class DeterministicGuestSecretProtector : IGuestSecretProtector
{
    private int _codeCounter;
    private int _tokenCounter;

    public string CreateVerificationCode() => (100000 + ++_codeCounter).ToString();

    public string CreateManagementToken() => $"management-token-{++_tokenCounter}";

    public string Hash(string secret) => $"hash:{secret}";

    public bool Matches(string secret, string expectedHash) => Hash(secret) == expectedHash;
}
