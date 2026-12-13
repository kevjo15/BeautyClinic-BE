using Application_Layer.Commands.AbsenceCommands.RemoveEmployeeAbsence;
using Application_Layer.Commands.AbsenceCommands.SetEmployeeAbsence;
using Application_Layer.Commands.BookingCommands.CreateBooking;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using FakeItEasy;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Test_Layer.TestDoubles;

namespace Test_Layer.BookingTests;

/// <summary>
/// ADR 0013 — DELIBERATE FLIP of the earlier characterization: bookings must
/// now lie within a concrete work day without absence. The pre-flip state
/// (03:00 accepted) was pinned green by `Booking_currently_accepts_times_
/// outside_work_days` before enforcement landed, in this same slice.
/// </summary>
[TestFixture]
public class WorkingTimeEnforcementTests
{
    [Test]
    public async Task Booking_outside_working_time_is_rejected_with_unavailable_message_and_zero_writes()
    {
        var bookingRepository = A.Fake<IBookingRepository>();
        var mapper = A.Fake<IApplicationMapper>();
        var serviceRepository = A.Fake<IServiceRepository>();
        var locationStaff = A.Fake<ILocationStaffRepository>();
        var eligibility = A.Fake<IEmployeeServiceEligibilityRepository>();
        var workingTime = A.Fake<IWorkingTimeService>();
        var stripe = A.Fake<IStripePaymentService>();
        var handler = new CreateBookingCommandHandler(
            bookingRepository, mapper, serviceRepository, A.Fake<IMediator>(),
            A.Fake<INotificationService>(), A.Fake<IConversationRepository>(),
            A.Fake<IUserRepository>(), stripe, locationStaff, eligibility,
            workingTime, A.Fake<IAuditEventWriter>(), ApplicationTransactionFakes.Create(),
            NullLogger<CreateBookingCommandHandler>.Instance, MerchantPaymentFakes.Connected(), Test_Layer.TestDoubles.BookingReviewFakes.Accessor(), A.Fake<IPaymentCustomerRepository>());

        var serviceId = Guid.NewGuid();
        var start = DateTime.Now.AddDays(30).Date.AddHours(3);
        var dto = new CreateBookingDTO
        {
            UserId = Guid.NewGuid().ToString(),
            ServiceId = serviceId,
            EmployeeId = "employee-1",
            StartTime = start,
            EndTime = start.AddMinutes(30),
        };
        A.CallTo(() => serviceRepository.GetServiceByIdAsync(serviceId))
            .Returns(new ServiceModel { Id = serviceId, Name = "Behandling", Price = 100m, Duration = TimeSpan.FromMinutes(30) });
        A.CallTo(() => locationStaff.IsActiveEmployeeAsync("employee-1")).Returns(true);
        A.CallTo(() => eligibility.IsEligibleAsync("employee-1", serviceId)).Returns(true);
        A.CallTo(() => stripe.IsConfigured).Returns(false);
        A.CallTo(() => workingTime.IsWithinWorkingTimeAsync("employee-1", dto.StartTime, dto.EndTime))
            .Returns(false);

        var result = await handler.Handle(new CreateBookingCommand(dto), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False,
                "FLIPPED: kl. 03:00 utan arbetsdag ska nu nekas serverside");
            Assert.That(result.Error, Does.Contain("inte längre tillgänglig"),
                "samma meddelande som slot-konflikt — ingen ny disclosure-yta");
        });
        A.CallTo(() => bookingRepository.TryAddIfNoConflictAsync(A<BookingModel>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Working_time_service_enforces_work_day_window_and_absence()
    {
        var workDayRepository = A.Fake<IEmployeeWorkDayRepository>();
        var absenceRepository = A.Fake<IEmployeeAbsenceRepository>();
        var service = new WorkingTimeService(workDayRepository, absenceRepository);

        var day = DateOnly.FromDateTime(DateTime.Now.AddDays(30));
        A.CallTo(() => workDayRepository.GetByEmployeeAndRangeAsync("employee-1", day, day))
            .Returns(
            [
                new EmployeeWorkDayModel
                {
                    EmployeeId = "employee-1",
                    Date = day,
                    StartTime = TimeSpan.FromHours(9),
                    EndTime = TimeSpan.FromHours(17),
                },
            ]);
        var dayStart = day.ToDateTime(TimeOnly.MinValue);

        var withinDay = await service.IsWithinWorkingTimeAsync(
            "employee-1", dayStart.AddHours(9), dayStart.AddHours(9.5));
        var exactWindow = await service.IsWithinWorkingTimeAsync(
            "employee-1", dayStart.AddHours(9), dayStart.AddHours(17));
        var beforeOpening = await service.IsWithinWorkingTimeAsync(
            "employee-1", dayStart.AddHours(8.5), dayStart.AddHours(9.5));
        var pastClosing = await service.IsWithinWorkingTimeAsync(
            "employee-1", dayStart.AddHours(16.5), dayStart.AddHours(17.5));
        var dayWithoutWorkDay = await service.IsWithinWorkingTimeAsync(
            "employee-1", dayStart.AddDays(1).AddHours(10), dayStart.AddDays(1).AddHours(10.5));

        A.CallTo(() => absenceRepository.IsAbsentOnAsync("employee-1", day)).Returns(true);
        var absentDay = await service.IsWithinWorkingTimeAsync(
            "employee-1", dayStart.AddHours(10), dayStart.AddHours(10.5));

        Assert.Multiple(() =>
        {
            Assert.That(withinDay, Is.True);
            Assert.That(exactWindow, Is.True, "exakt öppning–stängning är giltig");
            Assert.That(beforeOpening, Is.False);
            Assert.That(pastClosing, Is.False);
            Assert.That(dayWithoutWorkDay, Is.False);
            Assert.That(absentDay, Is.False, "frånvaro släcker en i övrigt giltig arbetsdag");
        });
    }

    [Test]
    public async Task Absence_set_and_remove_stage_mandatory_audit_and_deny_without_membership()
    {
        var absenceRepository = A.Fake<IEmployeeAbsenceRepository>();
        var locationStaff = A.Fake<ILocationStaffRepository>();
        var authorization = A.Fake<IBookingAuthorizationService>();
        var audit = A.Fake<IAuditEventWriter>();
        A.CallTo(() => locationStaff.IsActiveEmployeeAsync("employee-1")).Returns(true);
        var setHandler = new SetEmployeeAbsenceCommandHandler(
            absenceRepository, locationStaff, authorization, audit);
        var removeHandler = new RemoveEmployeeAbsenceCommandHandler(
            absenceRepository, authorization, audit);

        var set = await setHandler.Handle(
            new SetEmployeeAbsenceCommand("employee-1", "2026-09-07", "2026-09-11"),
            CancellationToken.None);

        Assert.That(set.Successful, Is.True, set.Error);
        A.CallTo(() => audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.AbsenceSet &&
                    draft.TargetType == AuditTargetTypes.EmployeeAbsence &&
                    draft.TargetId == "employee-1" &&
                    draft.Metadata!.Contains("2026-09-07"))))
            .MustHaveHappenedOnceExactly()
            .Then(A.CallTo(() => absenceRepository.AddAsync(
                    "employee-1", new DateOnly(2026, 9, 7), new DateOnly(2026, 9, 11)))
                .MustHaveHappenedOnceExactly());

        var absenceId = Guid.NewGuid();
        A.CallTo(() => absenceRepository.FindAsync("employee-1", absenceId))
            .Returns(new EmployeeAbsenceModel
            {
                Id = absenceId,
                EmployeeId = "employee-1",
                FromDate = new DateOnly(2026, 9, 7),
                ToDate = new DateOnly(2026, 9, 11),
            });
        A.CallTo(() => absenceRepository.RemoveAsync("employee-1", absenceId)).Returns(true);
        var removed = await removeHandler.Handle(
            new RemoveEmployeeAbsenceCommand("employee-1", absenceId), CancellationToken.None);
        Assert.That(removed.Successful, Is.True, removed.Error);
        A.CallTo(() => audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft => draft.Action == AuditActions.AbsenceRemoved)))
            .MustHaveHappenedOnceExactly();

        // Utan medlemskap: Denied-audit och noll mutationer.
        A.CallTo(() => authorization.EnsureCanManageSchedule("employee-1"))
            .Throws(new BusinessAccessDeniedException("no membership"));
        Assert.Multiple(() =>
        {
            Assert.That(
                () => setHandler.Handle(
                    new SetEmployeeAbsenceCommand("employee-1", "2026-09-07", "2026-09-11"),
                    CancellationToken.None),
                Throws.TypeOf<BusinessAccessDeniedException>());
            Assert.That(
                () => removeHandler.Handle(
                    new RemoveEmployeeAbsenceCommand("employee-1", absenceId), CancellationToken.None),
                Throws.TypeOf<BusinessAccessDeniedException>());
        });
        A.CallTo(() => audit.AppendBestEffortAsync(
                A<AuditEventDraft>.That.Matches(draft => draft.Outcome == AuditOutcome.Denied),
                A<CancellationToken>._))
            .MustHaveHappened(2, Times.Exactly);
        A.CallTo(() => absenceRepository.AddAsync(A<string>._, A<DateOnly>._, A<DateOnly>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Availability_skips_absent_days()
    {
        var bookingRepository = A.Fake<IBookingRepository>();
        var serviceRepository = A.Fake<IServiceRepository>();
        var workDayRepository = A.Fake<IEmployeeWorkDayRepository>();
        var locationStaff = A.Fake<ILocationStaffRepository>();
        var eligibility = A.Fake<IEmployeeServiceEligibilityRepository>();
        var absenceRepository = A.Fake<IEmployeeAbsenceRepository>();
        var handler = new Application_Layer.Queries.BookingQueries.GetAvailableTimeSlots
            .GetAvailableTimeSlotsQueryHandler(
                bookingRepository, serviceRepository, workDayRepository,
                locationStaff, eligibility, absenceRepository);

        var serviceId = Guid.NewGuid();
        var day = new DateTime(2026, 9, 7);
        var dateOnly = DateOnly.FromDateTime(day);
        A.CallTo(() => serviceRepository.GetServiceByIdAsync(serviceId))
            .Returns(new ServiceModel { Id = serviceId, Name = "Behandling", Duration = TimeSpan.FromMinutes(30) });
        A.CallTo(() => locationStaff.IsActiveEmployeeAsync("employee-1")).Returns(true);
        A.CallTo(() => eligibility.IsEligibleAsync("employee-1", serviceId)).Returns(true);
        A.CallTo(() => workDayRepository.GetByEmployeeAndRangeAsync("employee-1", A<DateOnly>._, A<DateOnly>._))
            .Returns(
            [
                new EmployeeWorkDayModel
                {
                    EmployeeId = "employee-1",
                    Date = dateOnly,
                    StartTime = TimeSpan.FromHours(9),
                    EndTime = TimeSpan.FromHours(17),
                },
            ]);
        A.CallTo(() => bookingRepository.GetByEmployeeAndRangeAsync("employee-1", A<DateTime>._, A<DateTime>._))
            .Returns([]);
        A.CallTo(() => absenceRepository.GetAbsentDatesAsync("employee-1", A<DateOnly>._, A<DateOnly>._))
            .Returns(new HashSet<DateOnly> { dateOnly });

        var slots = await handler.Handle(
            new Application_Layer.Queries.BookingQueries.GetAvailableTimeSlots
                .GetAvailableTimeSlotsQuery(serviceId, "employee-1", day),
            CancellationToken.None);

        Assert.That(slots, Is.Empty,
            "frånvarodag ger inga slots — oskiljbart från en dag utan arbetsdag");
    }
}
