using Application_Layer.Commands.BookingCommands.SetReceptionWorkflowStatus;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Application_Layer.Queries.BookingQueries.GetReceptionDay;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using FakeItEasy;

namespace Test_Layer.BookingTests;

public sealed class ReceptionWorkflowTests
{
    [Test]
    public async Task Reception_can_move_visit_through_the_complete_audited_workflow()
    {
        var booking = CreateBooking();
        var repository = A.Fake<IBookingRepository>();
        var authorization = A.Fake<IBookingAuthorizationService>();
        var audit = A.Fake<IAuditEventWriter>();
        var mapper = A.Fake<IApplicationMapper>();
        A.CallTo(() => repository.GetByIdForReceptionAsync(booking.Id)).Returns(booking);
        A.CallTo(() => mapper.ToBookingDto(booking)).ReturnsLazily(() => new BookingDTO
        {
            Id = booking.Id,
            Status = booking.Status.ToString(),
        });
        var handler = new SetReceptionWorkflowStatusCommandHandler(
            repository, authorization, audit, mapper, Test_Layer.TestDoubles.BookingReviewFakes.MutationLock(), Test_Layer.TestDoubles.ApplicationTransactionFakes.Create());

        var arrived = await handler.Handle(
            new SetReceptionWorkflowStatusCommand(booking.Id, BookingStatus.Arrived),
            CancellationToken.None);
        var started = await handler.Handle(
            new SetReceptionWorkflowStatusCommand(booking.Id, BookingStatus.InProgress),
            CancellationToken.None);
        var completed = await handler.Handle(
            new SetReceptionWorkflowStatusCommand(booking.Id, BookingStatus.Completed),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(arrived.Successful, Is.True, arrived.Error);
            Assert.That(started.Successful, Is.True, started.Error);
            Assert.That(completed.Successful, Is.True, completed.Error);
            Assert.That(completed.Data?.Status, Is.EqualTo("Completed"));
            Assert.That(booking.Status, Is.EqualTo(BookingStatus.Completed));
        });
        A.CallTo(() => authorization.EnsureCanOperateReception())
            .MustHaveHappened(3, Times.Exactly);
        A.CallTo(() => audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.BookingWorkflowStatusChanged &&
                    draft.TargetId == booking.Id.ToString() &&
                    draft.IncludeLocation)))
            .MustHaveHappened(3, Times.Exactly);
        A.CallTo(() => repository.UpdateAsync(booking))
            .MustHaveHappened(3, Times.Exactly);
    }

    [Test]
    public async Task Workflow_rejects_skipped_and_terminal_transitions_without_writing()
    {
        var booking = CreateBooking();
        var repository = A.Fake<IBookingRepository>();
        var authorization = A.Fake<IBookingAuthorizationService>();
        var audit = A.Fake<IAuditEventWriter>();
        var mapper = A.Fake<IApplicationMapper>();
        A.CallTo(() => repository.GetByIdForReceptionAsync(booking.Id)).Returns(booking);
        var handler = new SetReceptionWorkflowStatusCommandHandler(
            repository, authorization, audit, mapper, Test_Layer.TestDoubles.BookingReviewFakes.MutationLock(), Test_Layer.TestDoubles.ApplicationTransactionFakes.Create());

        var skipped = await handler.Handle(
            new SetReceptionWorkflowStatusCommand(booking.Id, BookingStatus.Completed),
            CancellationToken.None);
        booking.Status = BookingStatus.NoShow;
        var terminal = await handler.Handle(
            new SetReceptionWorkflowStatusCommand(booking.Id, BookingStatus.Arrived),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(skipped.Successful, Is.False);
            Assert.That(terminal.Successful, Is.False);
        });
        A.CallTo(() => audit.StageMandatory(A<AuditEventDraft>._))
            .MustNotHaveHappened();
        A.CallTo(() => repository.UpdateAsync(A<BookingModel>._))
            .MustNotHaveHappened();
    }

    /// <summary>
    /// Dagens besök är arbetsvyn för den som står i salongen. En ensam
    /// behandlare möter kunden och utför behandlingen själv — utan åtkomst
    /// blir vyn oanvändbar för henne. Gränsen går därför vid medlemskapet på
    /// salongen, inte vid en chefsroll.
    /// </summary>
    [Test]
    public void Staff_at_the_location_can_open_reception_but_an_outsider_cannot()
    {
        var employee = CreateAuthorization(LocationMembershipRole.Employee);
        var outsider = CreateAuthorization(null);

        Assert.Multiple(() =>
        {
            Assert.DoesNotThrow(employee.EnsureCanOperateReception);
            Assert.Throws<BusinessAccessDeniedException>(
                outsider.EnsureCanOperateReception);
        });
    }

    [Test]
    public async Task Reception_day_uses_one_exact_wall_date_and_server_authorization()
    {
        var repository = A.Fake<IBookingRepository>();
        var authorization = A.Fake<IBookingAuthorizationService>();
        var mapper = A.Fake<IApplicationMapper>();
        var rows = new List<BookingModel>
        {
            CreateBooking(start: new DateTime(2026, 7, 24, 14, 0, 0)),
            CreateBooking(start: new DateTime(2026, 7, 24, 9, 0, 0)),
        };
        A.CallTo(() => repository.GetByDateRangeAsync(
                new DateTime(2026, 7, 24),
                new DateTime(2026, 7, 25),
                true))
            .Returns(rows);
        A.CallTo(() => mapper.ToBookingDtoList(A<List<BookingModel>>._))
            .ReturnsLazily((List<BookingModel> ordered) => ordered
                .Select(row => new BookingDTO { Id = row.Id, StartTime = row.StartTime })
                .ToList());
        var handler = new GetReceptionDayQueryHandler(repository, authorization, mapper);

        var result = await handler.Handle(
            new GetReceptionDayQuery(new DateOnly(2026, 7, 24)),
            CancellationToken.None);

        Assert.That(result.Select(row => row.StartTime.Hour), Is.EqualTo(new[] { 9, 14 }));
        A.CallTo(() => authorization.EnsureCanOperateReception())
            .MustHaveHappenedOnceExactly();
    }

    private static BookingModel CreateBooking(DateTime? start = null) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = Guid.NewGuid(),
        OrganizationId = Guid.NewGuid(),
        LocationId = Guid.NewGuid(),
        UserId = "customer",
        ServiceId = Guid.NewGuid(),
        EmployeeId = "employee",
        StartTime = start ?? new DateTime(2026, 7, 24, 10, 0, 0),
        EndTime = (start ?? new DateTime(2026, 7, 24, 10, 0, 0)).AddHours(1),
        Status = BookingStatus.Active,
    };

    private static BookingAuthorizationService CreateAuthorization(
        LocationMembershipRole? role) =>
        new(new StubScopeAccessor(new ResolvedBusinessScope(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "staff-user",
            null,
            null,
            role)));

    private sealed class StubScopeAccessor : IBusinessScopeAccessor
    {
        public StubScopeAccessor(ResolvedBusinessScope current) => Current = current;
        public ResolvedBusinessScope Current { get; }
    }
}
