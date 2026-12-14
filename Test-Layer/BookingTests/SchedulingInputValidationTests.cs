using Application_Layer.Commands.AbsenceCommands.SetEmployeeAbsence;
using Application_Layer.Commands.ScheduleCommands.SetEmployeeSchedule;
using Application_Layer.Commands.WorkDayCommands.SetWorkDays;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using FakeItEasy;

namespace Test_Layer.BookingTests;

[TestFixture]
public sealed class SchedulingInputValidationTests
{
    [Test]
    public void Parser_accepts_documented_invariant_formats_only()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SchedulingInputParser.TryParseDate("2026-09-07", out _), Is.True);
            Assert.That(SchedulingInputParser.TryParseDate("07/09/2026", out _), Is.False);
            Assert.That(SchedulingInputParser.TryParseTimeOfDay("09:30:00", out _), Is.True);
            Assert.That(SchedulingInputParser.TryParseTimeOfDay("09:30", out _), Is.True);
            Assert.That(SchedulingInputParser.TryParseTimeOfDay("24:00:00", out _), Is.False);
            Assert.That(SchedulingInputParser.TryParseTimeOfDay("1.09:00:00", out _), Is.False);
        });
    }

    [Test]
    public async Task Working_time_rejects_exact_next_midnight_as_cross_day()
    {
        var workDays = A.Fake<IEmployeeWorkDayRepository>();
        var absences = A.Fake<IEmployeeAbsenceRepository>();
        var service = new WorkingTimeService(workDays, absences);
        var start = new DateTime(2026, 9, 7, 23, 30, 0);

        var allowed = await service.IsWithinWorkingTimeAsync(
            "employee-1", start, new DateTime(2026, 9, 8, 0, 0, 0));

        Assert.That(allowed, Is.False);
        A.CallTo(() => workDays.GetByEmployeeAndRangeAsync(
            A<string>._, A<DateOnly>._, A<DateOnly>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Schedule_rejects_reverse_or_out_of_day_intervals_before_write()
    {
        var repository = A.Fake<IEmployeeScheduleRepository>();
        var staff = A.Fake<ILocationStaffRepository>();
        A.CallTo(() => staff.IsActiveEmployeeAsync("employee-1")).Returns(true);
        var handler = new SetEmployeeScheduleCommandHandler(
            repository, A.Fake<IBookingAuthorizationService>(), staff, A.Fake<IAuditEventWriter>());

        var reverse = await handler.Handle(new SetEmployeeScheduleCommand(
            "employee-1",
            [
                new EmployeeScheduleDTO
                {
                    DayOfWeek = DayOfWeek.Monday,
                    StartTime = TimeSpan.FromHours(17),
                    EndTime = TimeSpan.FromHours(9),
                },
            ]), CancellationToken.None);

        var outsideDay = await handler.Handle(new SetEmployeeScheduleCommand(
            "employee-1",
            [
                new EmployeeScheduleDTO
                {
                    DayOfWeek = DayOfWeek.Tuesday,
                    StartTime = TimeSpan.FromHours(9),
                    EndTime = TimeSpan.FromDays(1),
                },
            ]), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(reverse.Successful, Is.False);
            Assert.That(outsideDay.Successful, Is.False);
        });
        A.CallTo(() => repository.SetScheduleAsync(A<string>._, A<List<EmployeeScheduleModel>>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task Work_days_reject_duplicate_dates_and_more_than_90_inclusive_days()
    {
        var repository = A.Fake<IEmployeeWorkDayRepository>();
        var staff = A.Fake<ILocationStaffRepository>();
        A.CallTo(() => staff.IsActiveEmployeeAsync("employee-1")).Returns(true);
        var handler = new SetWorkDaysCommandHandler(
            repository, A.Fake<IBookingAuthorizationService>(), staff, A.Fake<IAuditEventWriter>());

        var duplicate = await handler.Handle(new SetWorkDaysCommand
        {
            EmployeeId = "employee-1",
            Dto = new SetWorkDaysDTO
            {
                From = "2026-09-07",
                To = "2026-09-07",
                WorkDays =
                [
                    WorkDay("2026-09-07"),
                    WorkDay("2026-09-07"),
                ],
            },
        }, CancellationToken.None);
        var tooLong = await handler.Handle(new SetWorkDaysCommand
        {
            EmployeeId = "employee-1",
            Dto = new SetWorkDaysDTO
            {
                From = "2026-01-01",
                To = "2026-04-01",
            },
        }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(duplicate.Successful, Is.False);
            Assert.That(tooLong.Successful, Is.False, "91 inkluderade dagar ska nekas");
        });
        A.CallTo(() => repository.SetWorkDaysForRangeAsync(
            A<string>._, A<DateOnly>._, A<DateOnly>._, A<List<EmployeeWorkDayModel>>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task Absence_limit_is_366_inclusive_days()
    {
        var repository = A.Fake<IEmployeeAbsenceRepository>();
        var staff = A.Fake<ILocationStaffRepository>();
        A.CallTo(() => staff.IsActiveEmployeeAsync("employee-1")).Returns(true);
        var handler = new SetEmployeeAbsenceCommandHandler(
            repository, staff, A.Fake<IBookingAuthorizationService>(), A.Fake<IAuditEventWriter>());

        var accepted = await handler.Handle(
            new SetEmployeeAbsenceCommand("employee-1", "2026-01-01", "2027-01-01"),
            CancellationToken.None);
        var rejected = await handler.Handle(
            new SetEmployeeAbsenceCommand("employee-1", "2026-01-01", "2027-01-02"),
            CancellationToken.None);
        A.CallTo(() => repository.HasOverlapAsync(
                "employee-1", new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 2)))
            .Returns(true);
        var overlapping = await handler.Handle(
            new SetEmployeeAbsenceCommand("employee-1", "2026-05-01", "2026-05-02"),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(accepted.Successful, Is.True);
            Assert.That(rejected.Successful, Is.False);
            Assert.That(overlapping.Successful, Is.False);
            Assert.That(overlapping.FailureType, Is.EqualTo(OperationFailureType.Conflict));
        });
        A.CallTo(() => repository.AddAsync(
            "employee-1", new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 1)))
            .MustHaveHappenedOnceExactly();
    }

    private static EmployeeWorkDayDTO WorkDay(string date) => new()
    {
        Date = date,
        StartTime = "09:00:00",
        EndTime = "17:00:00",
    };
}
