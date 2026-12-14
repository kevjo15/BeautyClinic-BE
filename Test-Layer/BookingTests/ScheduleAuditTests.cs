using Application_Layer.Commands.ScheduleCommands.SetEmployeeSchedule;
using Application_Layer.Commands.WorkDayCommands.GenerateWorkDays;
using Application_Layer.Commands.WorkDayCommands.SetWorkDays;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;
using FakeItEasy;

namespace Test_Layer.BookingTests;

/// <summary>
/// ADR 0011 schedule/work-day category: schedule and work-day mutations stage
/// a mandatory audit row on the same unit of work with the affected employee
/// as target, and denied attempts become Denied events with zero writes.
/// </summary>
[TestFixture]
public class ScheduleAuditTests
{
    private IEmployeeScheduleRepository _scheduleRepository = null!;
    private IEmployeeWorkDayRepository _workDayRepository = null!;
    private IBookingAuthorizationService _authorization = null!;
    private ILocationStaffRepository _locationStaff = null!;
    private IAuditEventWriter _audit = null!;

    [SetUp]
    public void SetUp()
    {
        _scheduleRepository = A.Fake<IEmployeeScheduleRepository>();
        _workDayRepository = A.Fake<IEmployeeWorkDayRepository>();
        _authorization = A.Fake<IBookingAuthorizationService>();
        _locationStaff = A.Fake<ILocationStaffRepository>();
        _audit = A.Fake<IAuditEventWriter>();
        A.CallTo(() => _locationStaff.IsActiveEmployeeAsync(A<string>._)).Returns(true);
    }

    private static SetWorkDaysCommand WorkDaysCommand(string employeeId) => new()
    {
        EmployeeId = employeeId,
        Dto = new SetWorkDaysDTO
        {
            From = "2026-08-03",
            To = "2026-08-04",
            WorkDays =
            [
                new EmployeeWorkDayDTO { Date = "2026-08-03", StartTime = "09:00:00", EndTime = "17:00:00" },
                new EmployeeWorkDayDTO { Date = "2026-08-04", StartTime = "10:00:00", EndTime = "16:00:00" },
            ],
        },
    };

    [Test]
    public async Task Set_work_days_by_clinic_administrator_audits_actor_and_target_employee()
    {
        var handler = new SetWorkDaysCommandHandler(
            _workDayRepository, _authorization, _locationStaff, _audit);

        AuditEventDraft? staged = null;
        A.CallTo(() => _audit.StageMandatory(A<AuditEventDraft>._))
            .Invokes((AuditEventDraft draft) => staged = draft);

        var result = await handler.Handle(WorkDaysCommand("employee-1"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(staged, Is.Not.Null);
            Assert.That(staged!.Action, Is.EqualTo(AuditActions.WorkDaysSet));
            Assert.That(staged.TargetType, Is.EqualTo(AuditTargetTypes.EmployeeSchedule));
            Assert.That(staged.TargetId, Is.EqualTo("employee-1"));
            Assert.That(staged.Metadata, Does.Contain("\"workDayCount\":2")
                .And.Contain("2026-08-03").And.Contain("2026-08-04"));
        });

        // Staging före mutationen → samma SaveChanges som arbetsdagsraderna.
        A.CallTo(() => _audit.StageMandatory(A<AuditEventDraft>._)).MustHaveHappenedOnceExactly()
            .Then(A.CallTo(() => _workDayRepository.SetWorkDaysForRangeAsync(
                    "employee-1", A<DateOnly>._, A<DateOnly>._, A<List<Domain_Layer.Models.EmployeeWorkDayModel>>._))
                .MustHaveHappenedOnceExactly());

        // Den som ändrar någon annans dagar är klinikadministratören: aktören
        // är hon, target den anställda. En medarbetare får bara ändra sina egna.
        var managerScope = new ResolvedBusinessScope(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "manager-1", null, OrganizationMembershipRole.Administrator, null);
        var row = AuditEventFactory.Create(staged!, managerScope, null, DateTime.UtcNow, null);

        Assert.Multiple(() =>
        {
            Assert.That(row.ActorId, Is.EqualTo("manager-1"));
            Assert.That(row.TargetId, Is.EqualTo("employee-1"));
            Assert.That(row.LocationId, Is.EqualTo(managerScope.LocationId));
        });
    }

    [Test]
    public async Task Employee_changing_own_schedule_audits_self_actor()
    {
        var handler = new SetEmployeeScheduleCommandHandler(
            _scheduleRepository, _authorization, _locationStaff, _audit);

        AuditEventDraft? staged = null;
        A.CallTo(() => _audit.StageMandatory(A<AuditEventDraft>._))
            .Invokes((AuditEventDraft draft) => staged = draft);

        var result = await handler.Handle(new SetEmployeeScheduleCommand(
            "employee-1",
            [
                new EmployeeScheduleDTO
                {
                    DayOfWeek = DayOfWeek.Monday,
                    StartTime = TimeSpan.FromHours(9),
                    EndTime = TimeSpan.FromHours(17),
                },
            ]), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True, result.Error);
            Assert.That(staged, Is.Not.Null);
            Assert.That(staged!.Action, Is.EqualTo(AuditActions.ScheduleSet));
            Assert.That(staged.Metadata, Does.Contain("\"dayCount\":1"));
        });

        var selfScope = new ResolvedBusinessScope(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "employee-1", null, null, LocationMembershipRole.Employee);
        var row = AuditEventFactory.Create(staged!, selfScope, null, DateTime.UtcNow, null);

        Assert.Multiple(() =>
        {
            Assert.That(row.ActorId, Is.EqualTo("employee-1"), "egen schemaändring: aktör = target");
            Assert.That(row.TargetId, Is.EqualTo("employee-1"));
        });
    }

    [Test]
    public void Schedule_writes_denied_without_membership_write_denied_audit_and_no_changes()
    {
        A.CallTo(() => _authorization.EnsureCanManageSchedule("employee-1"))
            .Throws(new BusinessAccessDeniedException("no membership"));

        var scheduleHandler = new SetEmployeeScheduleCommandHandler(
            _scheduleRepository, _authorization, _locationStaff, _audit);
        var workDaysHandler = new SetWorkDaysCommandHandler(
            _workDayRepository, _authorization, _locationStaff, _audit);
        var generateHandler = new GenerateWorkDaysCommandHandler(
            _workDayRepository, _scheduleRepository, _authorization, _locationStaff, _audit);

        Assert.Multiple(() =>
        {
            Assert.That(
                () => scheduleHandler.Handle(new SetEmployeeScheduleCommand("employee-1", []), CancellationToken.None),
                Throws.TypeOf<BusinessAccessDeniedException>());
            Assert.That(
                () => workDaysHandler.Handle(WorkDaysCommand("employee-1"), CancellationToken.None),
                Throws.TypeOf<BusinessAccessDeniedException>());
            Assert.That(
                () => generateHandler.Handle(
                    new GenerateWorkDaysCommand
                    {
                        EmployeeId = "employee-1",
                        Dto = new GenerateWorkDaysDTO { From = "2026-08-03", To = "2026-08-04" },
                    },
                    CancellationToken.None),
                Throws.TypeOf<BusinessAccessDeniedException>());
        });

        A.CallTo(() => _audit.AppendBestEffortAsync(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Outcome == AuditOutcome.Denied &&
                    draft.TargetId == "employee-1"),
                A<CancellationToken>._))
            .MustHaveHappened(3, Times.Exactly);
        A.CallTo(() => _audit.StageMandatory(A<AuditEventDraft>._)).MustNotHaveHappened();
        A.CallTo(() => _scheduleRepository.SetScheduleAsync(A<string>._, A<List<Domain_Layer.Models.EmployeeScheduleModel>>._))
            .MustNotHaveHappened();
        A.CallTo(() => _workDayRepository.SetWorkDaysForRangeAsync(
                A<string>._, A<DateOnly>._, A<DateOnly>._, A<List<Domain_Layer.Models.EmployeeWorkDayModel>>._))
            .MustNotHaveHappened();
    }
}
