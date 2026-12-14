using Application_Layer.Commands.BookingCommands.AssignEmployee;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Application_Layer.Queries.BookingQueries.GetAvailableTimeSlots;
using Domain_Layer.Common;
using Domain_Layer.Models;
using FakeItEasy;
using Test_Layer.TestDoubles;

namespace Test_Layer.BookingTests;

/// <summary>
/// ADR 0012 Phase 3a — DELIBERATE FLIP of the earlier characterization: an
/// active Location Employee is now offered/bookable ONLY for services they
/// hold an active eligibility for. Missing eligibility is indistinguishable
/// from an unknown employee (empty availability / not-found).
/// </summary>
[TestFixture]
public class EmployeeEligibilityCharacterizationTests
{
    private IBookingRepository _bookingRepository = null!;
    private ILocationStaffRepository _locationStaff = null!;
    private IEmployeeServiceEligibilityRepository _eligibility = null!;
    private IEmployeeAbsenceRepository _absence = null!;
    private Application_Layer.Common.IWorkingTimeService _workingTime = null!;

    [SetUp]
    public void SetUp()
    {
        _bookingRepository = A.Fake<IBookingRepository>();
        _locationStaff = A.Fake<ILocationStaffRepository>();
        _eligibility = A.Fake<IEmployeeServiceEligibilityRepository>();
        _absence = A.Fake<IEmployeeAbsenceRepository>();
        _workingTime = A.Fake<Application_Layer.Common.IWorkingTimeService>();
        A.CallTo(() => _locationStaff.IsActiveEmployeeAsync("employee-1")).Returns(true);
        A.CallTo(() => _workingTime.IsWithinWorkingTimeAsync(A<string>._, A<DateTime>._, A<DateTime>._))
            .Returns(true);
        A.CallTo(() => _absence.GetAbsentDatesAsync(A<string>._, A<DateOnly>._, A<DateOnly>._))
            .Returns(new HashSet<DateOnly>());
    }

    private GetAvailableTimeSlotsQueryHandler AvailabilityHandler(
        Guid serviceId, DateTime day)
    {
        var serviceRepository = A.Fake<IServiceRepository>();
        var workDayRepository = A.Fake<IEmployeeWorkDayRepository>();
        A.CallTo(() => serviceRepository.GetServiceByIdAsync(serviceId))
            .Returns(new ServiceModel { Id = serviceId, Name = "Behandling", Duration = TimeSpan.FromMinutes(30) });
        A.CallTo(() => workDayRepository.GetByEmployeeAndRangeAsync(
                "employee-1", A<DateOnly>._, A<DateOnly>._))
            .Returns(
            [
                new EmployeeWorkDayModel
                {
                    EmployeeId = "employee-1",
                    Date = DateOnly.FromDateTime(day),
                    StartTime = TimeSpan.FromHours(9),
                    EndTime = TimeSpan.FromHours(17),
                },
            ]);
        A.CallTo(() => _bookingRepository.GetByEmployeeAndRangeAsync(
                "employee-1", A<DateTime>._, A<DateTime>._))
            .Returns([]);
        return new GetAvailableTimeSlotsQueryHandler(
            _bookingRepository, serviceRepository, workDayRepository, _locationStaff,
            _eligibility, _absence);
    }

    [Test]
    public async Task Availability_offers_only_eligible_employees_for_a_service()
    {
        var serviceId = Guid.NewGuid();
        var day = new DateTime(2026, 8, 3);
        var handler = AvailabilityHandler(serviceId, day);

        A.CallTo(() => _eligibility.IsEligibleAsync("employee-1", serviceId)).Returns(true);
        var eligibleSlots = await handler.Handle(
            new GetAvailableTimeSlotsQuery(serviceId, "employee-1", day), CancellationToken.None);

        A.CallTo(() => _eligibility.IsEligibleAsync("employee-1", serviceId)).Returns(false);
        var ineligibleSlots = await handler.Handle(
            new GetAvailableTimeSlotsQuery(serviceId, "employee-1", day), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(eligibleSlots, Is.Not.Empty, "eligibility + arbetsdag ⇒ bokningsbar");
            Assert.That(ineligibleSlots, Is.Empty,
                "utan eligibility: samma tomma svar som för okänd/inaktiv anställd");
        });
    }

    [Test]
    public async Task Assign_employee_rejects_active_employee_without_eligibility_as_not_found()
    {
        var handler = new AssignEmployeeCommandHandler(
            _bookingRepository, A.Fake<IConversationRepository>(), A.Fake<IApplicationMapper>(),
            A.Fake<IBookingAuthorizationService>(), _locationStaff, _eligibility,
            _workingTime, A.Fake<IAuditEventWriter>(), ApplicationTransactionFakes.Create(), Test_Layer.TestDoubles.BookingReviewFakes.MutationLock());

        var booking = new BookingModel
        {
            Id = Guid.NewGuid(),
            UserId = "customer-1",
            ServiceId = Guid.NewGuid(),
            StartTime = new DateTime(2026, 8, 3, 10, 0, 0),
            EndTime = new DateTime(2026, 8, 3, 10, 30, 0),
            ConversationId = Guid.NewGuid(),
        };
        A.CallTo(() => _bookingRepository.GetByIdAsync(booking.Id)).Returns(booking);
        A.CallTo(() => _eligibility.IsEligibleAsync("employee-1", booking.ServiceId)).Returns(false);

        var denied = await handler.Handle(
            new AssignEmployeeCommand { BookingId = booking.Id, EmployeeId = "employee-1" },
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(denied.Successful, Is.False);
            Assert.That(denied.FailureType, Is.EqualTo(OperationFailureType.NotFound),
                "eligibility-saknad ska vara oskiljbar från okänd anställd");
            Assert.That(booking.EmployeeId, Is.Null.Or.Empty);
        });
        A.CallTo(() => _bookingRepository.UpdateAsync(A<BookingModel>._)).MustNotHaveHappened();

        // Med eligibility går tilldelningen igenom som förr.
        A.CallTo(() => _eligibility.IsEligibleAsync("employee-1", booking.ServiceId)).Returns(true);
        A.CallTo(() => _bookingRepository.HasConflictAsync(
                booking.Id, "employee-1", booking.StartTime, booking.EndTime))
            .Returns(false);

        var granted = await handler.Handle(
            new AssignEmployeeCommand { BookingId = booking.Id, EmployeeId = "employee-1" },
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(granted.Successful, Is.True, granted.Error);
            Assert.That(booking.EmployeeId, Is.EqualTo("employee-1"));
        });
    }
}
