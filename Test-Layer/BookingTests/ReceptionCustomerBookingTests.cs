using Application_Layer.Commands.ReceptionCommands.CreateCustomerRecord;
using Application_Layer.Commands.ReceptionCommands.CreateReceptionBooking;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Application_Layer.Queries.ReceptionQueries.SearchCustomerRecords;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using FakeItEasy;
using Test_Layer.TestDoubles;

namespace Test_Layer.BookingTests;

public sealed class ReceptionCustomerBookingTests
{
    /// <summary>
    /// En tid byggd som "nu plus n\u00e5gra timmar" korsar midnatt n\u00e4r sviten k\u00f6rs p\u00e5
    /// kv\u00e4llen, och d\u00e5 avvisas bokningen med r\u00e4tt \u2014 resultatet skulle spegla
    /// klockslaget i st\u00e4llet f\u00f6r koden. Morgondagens f\u00f6rmiddag \u00e4r alltid giltig.
    /// </summary>
    private static DateTime NextMorning() =>
        SwedishTime.Now.Date.AddDays(1).AddHours(10);

    [Test]
    public async Task Creating_customer_record_does_not_create_or_link_an_identity()
    {
        var authorization = A.Fake<IBookingAuthorizationService>();
        var customers = A.Fake<ICustomerRecordRepository>();
        var audit = A.Fake<IAuditEventWriter>();
        CustomerRecordModel? persisted = null;
        A.CallTo(() => customers.AddAsync(A<CustomerRecordModel>._))
            .Invokes((CustomerRecordModel customer) => persisted = customer);
        var handler = new CreateCustomerRecordCommandHandler(
            authorization, customers, audit);

        var result = await handler.Handle(new CreateCustomerRecordCommand(
            new CreateReceptionCustomerDTO
            {
                FirstName = "  Elsa ",
                LastName = " Andersson  ",
                PhoneNumber = "070-123 45 67",
            }), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(persisted, Is.Not.Null);
            Assert.That(persisted!.FirstName, Is.EqualTo("Elsa"));
            Assert.That(persisted.LastName, Is.EqualTo("Andersson"));
            Assert.That(persisted.NormalizedPhoneNumber, Is.EqualTo("0701234567"));
            Assert.That(persisted.LinkedUserId, Is.Null);
            Assert.That(result.Data?.HasLinkedAccount, Is.False);
        });
        A.CallTo(() => authorization.EnsureCanOperateReception())
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.CustomerRecordCreated &&
                    draft.TargetId == persisted!.Id.ToString() &&
                    draft.IncludeLocation)))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Customer_search_is_bounded_and_audited_without_query_text()
    {
        var authorization = A.Fake<IBookingAuthorizationService>();
        var customers = A.Fake<ICustomerRecordRepository>();
        var audit = A.Fake<IAuditEventWriter>();
        A.CallTo(() => customers.SearchAsync("Elsa", 20))
            .Returns(new List<CustomerRecordModel>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    FirstName = "Elsa",
                    LastName = "Andersson",
                    Email = "elsa@example.test",
                },
            });
        var handler = new SearchCustomerRecordsQueryHandler(
            authorization, customers, audit);

        var result = await handler.Handle(
            new SearchCustomerRecordsQuery("  Elsa "),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(result.Data, Has.Count.EqualTo(1));
            Assert.That(result.Data![0].FirstName, Is.EqualTo("Elsa"));
        });
        A.CallTo(() => customers.SearchAsync("Elsa", 20))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => audit.AppendBestEffortAsync(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.CustomerRecordsSearched &&
                    draft.Metadata != null &&
                    draft.Metadata.Contains("\"resultCount\":1") &&
                    !draft.Metadata.Contains("Elsa")),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [TestCase(BookingSource.StaffAssisted)]
    [TestCase(BookingSource.WalkIn)]
    public async Task Reception_booking_uses_customer_record_service_duration_and_source(
        BookingSource source)
    {
        var customer = new CustomerRecordModel
        {
            Id = Guid.NewGuid(),
            FirstName = "Elsa",
            LastName = "Andersson",
        };
        var service = new ServiceModel
        {
            Id = Guid.NewGuid(),
            Name = "Ansiktsbehandling",
            Duration = TimeSpan.FromMinutes(45),
        };
        var employeeId = "employee-1";
        var start = NextMorning();
        var authorization = A.Fake<IBookingAuthorizationService>();
        var customers = A.Fake<ICustomerRecordRepository>();
        var services = A.Fake<IServiceRepository>();
        var staff = A.Fake<ILocationStaffRepository>();
        var eligibility = A.Fake<IEmployeeServiceEligibilityRepository>();
        var workingTime = A.Fake<IWorkingTimeService>();
        var bookings = A.Fake<IBookingRepository>();
        var audit = A.Fake<IAuditEventWriter>();
        var transactions = ApplicationTransactionFakes.CreateContext();
        A.CallTo(() => customers.GetByIdAsync(customer.Id)).Returns(customer);
        A.CallTo(() => services.GetServiceByIdAsync(service.Id)).Returns(service);
        A.CallTo(() => staff.IsActiveEmployeeAsync(employeeId)).Returns(true);
        A.CallTo(() => eligibility.IsEligibleAsync(employeeId, service.Id)).Returns(true);
        A.CallTo(() => workingTime.IsWithinWorkingTimeAsync(
                employeeId, A<DateTime>._, A<DateTime>._))
            .Returns(true);
        A.CallTo(() => bookings.TryAddIfNoConflictAsync(A<BookingModel>._))
            .Returns(true);
        var handler = new CreateReceptionBookingCommandHandler(
            authorization,
            customers,
            services,
            staff,
            eligibility,
            workingTime,
            bookings,
            audit,
            transactions.Manager,
            new ApplicationMapper());

        var result = await handler.Handle(new CreateReceptionBookingCommand(
            customer.Id,
            service.Id,
            employeeId,
            start,
            source), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(result.Data?.UserId, Is.Null);
            Assert.That(result.Data?.CustomerRecordId, Is.EqualTo(customer.Id));
            Assert.That(result.Data?.CustomerName, Is.EqualTo("Elsa Andersson"));
            Assert.That(result.Data?.StartTime, Is.EqualTo(start));
            Assert.That(result.Data?.EndTime, Is.EqualTo(start.AddMinutes(45)));
            Assert.That(result.Data?.Source, Is.EqualTo(source.ToString()));
            Assert.That(result.Data?.PaymentStatus, Is.EqualTo("None"));
        });
        A.CallTo(() => audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.BookingCreated &&
                    draft.IncludeLocation &&
                    draft.Metadata != null &&
                    draft.Metadata.Contains(source.ToString()))))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => transactions.GetTransaction().CommitAsync(
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Reception_booking_conflict_rolls_back_and_discards_staged_audit()
    {
        var customer = new CustomerRecordModel { Id = Guid.NewGuid() };
        var service = new ServiceModel
        {
            Id = Guid.NewGuid(),
            Duration = TimeSpan.FromMinutes(30),
        };
        var authorization = A.Fake<IBookingAuthorizationService>();
        var customers = A.Fake<ICustomerRecordRepository>();
        var services = A.Fake<IServiceRepository>();
        var staff = A.Fake<ILocationStaffRepository>();
        var eligibility = A.Fake<IEmployeeServiceEligibilityRepository>();
        var workingTime = A.Fake<IWorkingTimeService>();
        var bookings = A.Fake<IBookingRepository>();
        var audit = A.Fake<IAuditEventWriter>();
        var transactions = ApplicationTransactionFakes.CreateContext();
        A.CallTo(() => customers.GetByIdAsync(customer.Id)).Returns(customer);
        A.CallTo(() => services.GetServiceByIdAsync(service.Id)).Returns(service);
        A.CallTo(() => staff.IsActiveEmployeeAsync("employee-1")).Returns(true);
        A.CallTo(() => eligibility.IsEligibleAsync("employee-1", service.Id)).Returns(true);
        A.CallTo(() => workingTime.IsWithinWorkingTimeAsync(
                "employee-1", A<DateTime>._, A<DateTime>._))
            .Returns(true);
        A.CallTo(() => bookings.TryAddIfNoConflictAsync(A<BookingModel>._))
            .Returns(false);
        var handler = new CreateReceptionBookingCommandHandler(
            authorization,
            customers,
            services,
            staff,
            eligibility,
            workingTime,
            bookings,
            audit,
            transactions.Manager,
            new ApplicationMapper());

        var result = await handler.Handle(new CreateReceptionBookingCommand(
            customer.Id,
            service.Id,
            "employee-1",
            NextMorning(),
            BookingSource.StaffAssisted), CancellationToken.None);

        Assert.That(result.Successful, Is.False);
        A.CallTo(() => transactions.GetTransaction().RollbackAsync(
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => audit.DiscardStaged()).MustHaveHappenedOnceExactly();
        A.CallTo(() => transactions.GetTransaction().CommitAsync(
                A<CancellationToken>._))
            .MustNotHaveHappened();
    }
}
