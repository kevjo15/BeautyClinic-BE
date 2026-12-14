using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using MediatR;

namespace Application_Layer.Queries.WorkDayQueries.GetWorkDays;

public class GetWorkDaysQueryHandler : IRequestHandler<GetWorkDaysQuery, List<ScheduledWorkDayDTO>>
{
    private readonly IEmployeeWorkDayRepository _workDayRepository;
    private readonly IBookingAuthorizationService _authorization;

    public GetWorkDaysQueryHandler(
        IEmployeeWorkDayRepository workDayRepository,
        IBookingAuthorizationService authorization)
    {
        _workDayRepository = workDayRepository;
        _authorization = authorization;
    }

    public async Task<List<ScheduledWorkDayDTO>> Handle(GetWorkDaysQuery request, CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageSchedule(request.EmployeeId);
        var workDays = await _workDayRepository.GetAcrossLocationsForSchedulingAsync(
            request.EmployeeId, request.From, request.To);

        return workDays
            .OrderBy(w => w.Day.Date)
            .Select(w => new ScheduledWorkDayDTO
            {
                Date = w.Day.Date.ToString("yyyy-MM-dd"),
                StartTime = w.Day.StartTime.ToString(@"hh\:mm\:ss"),
                EndTime = w.Day.EndTime.ToString(@"hh\:mm\:ss"),
                BreakStart = w.Day.BreakStart?.ToString(@"hh\:mm\:ss"),
                BreakEnd = w.Day.BreakEnd?.ToString(@"hh\:mm\:ss"),
                LocationName = w.LocationName,
                IsAtCurrentLocation = w.IsAtCurrentLocation,
            })
            .ToList();
    }
}
