using Application_Layer.Commands.WorkDayCommands.GenerateWorkDays;
using Application_Layer.Commands.WorkDayCommands.SetWorkDays;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Queries.BookingQueries.GetAvailableTimeSlots;
using Domain_Layer.Models;
using FakeItEasy;

namespace Test_Layer.BookingTests;

/// <summary>
/// ADR 0014: en valfri rast per arbetsdag. Slots och bokningar som överlappar
/// rasten nekas; rastfria dagar beter sig exakt som före migrationen.
/// </summary>
[TestFixture]
public class BreakEnforcementTests
{
    [Test]
    public async Task Working_time_service_rejects_intervals_overlapping_the_break()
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
                    BreakStart = TimeSpan.FromHours(12),
                    BreakEnd = TimeSpan.FromHours(13),
                },
            ]);
        var dayStart = day.ToDateTime(TimeOnly.MinValue);

        Assert.Multiple(async () =>
        {
            Assert.That(await service.IsWithinWorkingTimeAsync(
                "employee-1", dayStart.AddHours(11.5), dayStart.AddHours(12.5)), Is.False,
                "överlappar rastens start");
            Assert.That(await service.IsWithinWorkingTimeAsync(
                "employee-1", dayStart.AddHours(12), dayStart.AddHours(13)), Is.False,
                "hela rasten");
            Assert.That(await service.IsWithinWorkingTimeAsync(
                "employee-1", dayStart.AddHours(11), dayStart.AddHours(12)), Is.True,
                "slutar exakt vid raststart — giltigt");
            Assert.That(await service.IsWithinWorkingTimeAsync(
                "employee-1", dayStart.AddHours(13), dayStart.AddHours(14)), Is.True,
                "börjar exakt vid rastslut — giltigt");
        });
    }

    [Test]
    public async Task Availability_excludes_slots_overlapping_the_break_and_offers_the_rest()
    {
        var bookingRepository = A.Fake<IBookingRepository>();
        var serviceRepository = A.Fake<IServiceRepository>();
        var workDayRepository = A.Fake<IEmployeeWorkDayRepository>();
        var locationStaff = A.Fake<ILocationStaffRepository>();
        var eligibility = A.Fake<IEmployeeServiceEligibilityRepository>();
        var absenceRepository = A.Fake<IEmployeeAbsenceRepository>();
        var handler = new GetAvailableTimeSlotsQueryHandler(
            bookingRepository, serviceRepository, workDayRepository,
            locationStaff, eligibility, absenceRepository);

        var serviceId = Guid.NewGuid();
        var day = new DateTime(2026, 9, 7);
        A.CallTo(() => serviceRepository.GetServiceByIdAsync(serviceId))
            .Returns(new ServiceModel { Id = serviceId, Name = "Behandling", Duration = TimeSpan.FromMinutes(30) });
        A.CallTo(() => locationStaff.IsActiveEmployeeAsync("employee-1")).Returns(true);
        A.CallTo(() => eligibility.IsEligibleAsync("employee-1", serviceId)).Returns(true);
        A.CallTo(() => absenceRepository.GetAbsentDatesAsync("employee-1", A<DateOnly>._, A<DateOnly>._))
            .Returns(new HashSet<DateOnly>());
        A.CallTo(() => workDayRepository.GetByEmployeeAndRangeAsync("employee-1", A<DateOnly>._, A<DateOnly>._))
            .Returns(
            [
                new EmployeeWorkDayModel
                {
                    EmployeeId = "employee-1",
                    Date = DateOnly.FromDateTime(day),
                    StartTime = TimeSpan.FromHours(9),
                    EndTime = TimeSpan.FromHours(17),
                    BreakStart = TimeSpan.FromHours(12),
                    BreakEnd = TimeSpan.FromHours(13),
                },
            ]);
        A.CallTo(() => bookingRepository.GetByEmployeeAndRangeAsync("employee-1", A<DateTime>._, A<DateTime>._))
            .Returns([]);

        var slots = await handler.Handle(
            new GetAvailableTimeSlotsQuery(serviceId, "employee-1", day), CancellationToken.None);

        var daySlots = slots.Single(slot => slot.Date == day).AvailableSlots;
        bool AvailableAt(double hour) => daySlots
            .Single(slot => slot.StartTime == day.AddHours(hour)).IsAvailable;

        Assert.Multiple(() =>
        {
            Assert.That(AvailableAt(11.5), Is.True, "11:30–12:00 slutar vid raststart");
            Assert.That(AvailableAt(12), Is.False, "12:00–12:30 ligger i rasten");
            Assert.That(AvailableAt(12.5), Is.False, "12:30–13:00 ligger i rasten");
            Assert.That(AvailableAt(13), Is.True, "13:00–13:30 börjar vid rastslut");
        });
    }

    [Test]
    public async Task Set_work_days_rejects_partial_break_and_break_outside_window()
    {
        var workDayRepository = A.Fake<IEmployeeWorkDayRepository>();
        var locationStaff = A.Fake<ILocationStaffRepository>();
        A.CallTo(() => locationStaff.IsActiveEmployeeAsync("employee-1")).Returns(true);
        var handler = new SetWorkDaysCommandHandler(
            workDayRepository, A.Fake<IBookingAuthorizationService>(), locationStaff,
            A.Fake<IAuditEventWriter>());

        SetWorkDaysCommand Command(string? breakStart, string? breakEnd) => new()
        {
            EmployeeId = "employee-1",
            Dto = new SetWorkDaysDTO
            {
                From = "2026-09-07",
                To = "2026-09-07",
                WorkDays =
                [
                    new EmployeeWorkDayDTO
                    {
                        Date = "2026-09-07",
                        StartTime = "09:00:00",
                        EndTime = "17:00:00",
                        BreakStart = breakStart,
                        BreakEnd = breakEnd,
                    },
                ],
            },
        };

        var partial = await handler.Handle(Command("12:00:00", null), CancellationToken.None);
        var outside = await handler.Handle(Command("08:00:00", "09:30:00"), CancellationToken.None);
        var valid = await handler.Handle(Command("12:00:00", "13:00:00"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(partial.Successful, Is.False, "raststart utan rastslut ska nekas");
            Assert.That(outside.Successful, Is.False, "rast utanför arbetsfönstret ska nekas");
            Assert.That(valid.Successful, Is.True, valid.Error);
        });
        A.CallTo(() => workDayRepository.SetWorkDaysForRangeAsync(
                "employee-1", A<DateOnly>._, A<DateOnly>._,
                A<List<EmployeeWorkDayModel>>.That.Matches(workDays =>
                    workDays.Single().BreakStart == TimeSpan.FromHours(12) &&
                    workDays.Single().BreakEnd == TimeSpan.FromHours(13))))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Generate_work_days_propagates_template_break()
    {
        var workDayRepository = A.Fake<IEmployeeWorkDayRepository>();
        var scheduleRepository = A.Fake<IEmployeeScheduleRepository>();
        var locationStaff = A.Fake<ILocationStaffRepository>();
        A.CallTo(() => locationStaff.IsActiveEmployeeAsync("employee-1")).Returns(true);
        A.CallTo(() => scheduleRepository.GetByEmployeeIdAsync("employee-1"))
            .Returns(
            [
                new EmployeeScheduleModel
                {
                    EmployeeId = "employee-1",
                    DayOfWeek = DayOfWeek.Monday,
                    StartTime = TimeSpan.FromHours(9),
                    EndTime = TimeSpan.FromHours(17),
                    BreakStart = TimeSpan.FromHours(12),
                    BreakEnd = TimeSpan.FromHours(13),
                },
            ]);
        var handler = new GenerateWorkDaysCommandHandler(
            workDayRepository, scheduleRepository, A.Fake<IBookingAuthorizationService>(),
            locationStaff, A.Fake<IAuditEventWriter>());

        // 2026-09-07 är en måndag.
        var result = await handler.Handle(new GenerateWorkDaysCommand
        {
            EmployeeId = "employee-1",
            Dto = new GenerateWorkDaysDTO { From = "2026-09-07", To = "2026-09-07" },
        }, CancellationToken.None);

        Assert.That(result.Successful, Is.True, result.Error);
        A.CallTo(() => workDayRepository.SetWorkDaysForRangeAsync(
                "employee-1", A<DateOnly>._, A<DateOnly>._,
                A<List<EmployeeWorkDayModel>>.That.Matches(workDays =>
                    workDays.Single().BreakStart == TimeSpan.FromHours(12) &&
                    workDays.Single().BreakEnd == TimeSpan.FromHours(13))))
            .MustHaveHappenedOnceExactly();
    }
}
