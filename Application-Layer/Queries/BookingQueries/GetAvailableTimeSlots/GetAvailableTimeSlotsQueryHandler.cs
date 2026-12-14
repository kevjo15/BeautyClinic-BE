using MediatR;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;

namespace Application_Layer.Queries.BookingQueries.GetAvailableTimeSlots;

public class GetAvailableTimeSlotsQueryHandler : IRequestHandler<GetAvailableTimeSlotsQuery, List<AvailableTimeSlotDTO>>
{
    private readonly IBookingRepository _bookingRepository;
    private readonly IServiceRepository _serviceRepository;
    private readonly IEmployeeWorkDayRepository _workDayRepository;
    private readonly ILocationStaffRepository _locationStaffRepository;
    private readonly IEmployeeServiceEligibilityRepository _eligibilityRepository;
    private readonly IEmployeeAbsenceRepository _absenceRepository;

    public GetAvailableTimeSlotsQueryHandler(
        IBookingRepository bookingRepository,
        IServiceRepository serviceRepository,
        IEmployeeWorkDayRepository workDayRepository,
        ILocationStaffRepository locationStaffRepository,
        IEmployeeServiceEligibilityRepository eligibilityRepository,
        IEmployeeAbsenceRepository absenceRepository)
    {
        _bookingRepository = bookingRepository;
        _serviceRepository = serviceRepository;
        _workDayRepository = workDayRepository;
        _locationStaffRepository = locationStaffRepository;
        _eligibilityRepository = eligibilityRepository;
        _absenceRepository = absenceRepository;
    }

    public async Task<List<AvailableTimeSlotDTO>> Handle(GetAvailableTimeSlotsQuery request, CancellationToken cancellationToken)
    {
        var service = await _serviceRepository.GetServiceByIdAsync(request.ServiceId);
        if (service == null)
            throw new KeyNotFoundException($"Service with ID {request.ServiceId} was not found.");

        if (!await _locationStaffRepository.IsActiveEmployeeAsync(request.EmployeeId))
            return [];

        // ADR 0012: samma tomma svar som för inaktivt medlemskap — ingen skillnad
        // som avslöjar om personen finns men saknar eligibility för behandlingen.
        if (!await _eligibilityRepository.IsEligibleAsync(request.EmployeeId, request.ServiceId))
            return [];

        var fromDateOnly = DateOnly.FromDateTime(request.StartDate);
        var toDateOnly = DateOnly.FromDateTime(request.EndDate);

        var workDays = await _workDayRepository.GetByEmployeeAndRangeAsync(request.EmployeeId, fromDateOnly, toDateOnly);
        var workDayByDate = workDays.ToDictionary(w => w.Date);
        // ADR 0013: frånvarodagar producerar inga slots — oskiljbart från lediga dagar.
        var absentDates = await _absenceRepository.GetAbsentDatesAsync(
            request.EmployeeId, fromDateOnly, toDateOnly);

        var existingBookings = await _bookingRepository.GetByEmployeeAndRangeAsync(
            request.EmployeeId, request.StartDate, request.EndDate);

        var result = new List<AvailableTimeSlotDTO>();

        for (var date = request.StartDate; date <= request.EndDate; date = date.AddDays(1))
        {
            var dateOnly = DateOnly.FromDateTime(date);
            if (!workDayByDate.TryGetValue(dateOnly, out var workDay))
                continue;
            if (absentDates.Contains(dateOnly))
                continue;

            var daySlots = new AvailableTimeSlotDTO
            {
                Date = date,
                AvailableSlots = new List<TimeSlot>()
            };

            var currentTime = date.Date + workDay.StartTime;
            var workEnd = date.Date + workDay.EndTime;

            // ADR 0014: slots som överlappar rasten erbjuds inte.
            var breakStart = workDay.BreakStart.HasValue
                ? date.Date + workDay.BreakStart.Value
                : (DateTime?)null;
            var breakEnd = workDay.BreakEnd.HasValue
                ? date.Date + workDay.BreakEnd.Value
                : (DateTime?)null;

            while (currentTime.Add(service.Duration) <= workEnd)
            {
                var slotEnd = currentTime.Add(service.Duration);
                var overlapsBreak = breakStart.HasValue &&
                    currentTime < breakEnd!.Value && slotEnd > breakStart.Value;
                var isSlotAvailable = !overlapsBreak && !existingBookings.Any(booking =>
                    (currentTime >= booking.StartTime && currentTime < booking.EndTime) ||
                    (slotEnd > booking.StartTime && slotEnd <= booking.EndTime) ||
                    (currentTime <= booking.StartTime && slotEnd >= booking.EndTime));

                daySlots.AvailableSlots.Add(new TimeSlot
                {
                    StartTime = currentTime,
                    EndTime = slotEnd,
                    IsAvailable = isSlotAvailable
                });

                currentTime = currentTime.AddMinutes(30);
            }

            if (daySlots.AvailableSlots.Any(s => s.IsAvailable))
                result.Add(daySlots);
        }

        return result;
    }
}
