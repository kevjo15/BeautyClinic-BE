using Application_Layer.Interfaces;

namespace Application_Layer.Common;

public interface IWorkingTimeService
{
    /// <summary>
    /// ADR 0013: intervallet måste ligga inom en konkret arbetsdag för den
    /// anställda och dagen får inte täckas av frånvaro. Samma definition som
    /// availability-frågan bygger sina slots på.
    /// </summary>
    Task<bool> IsWithinWorkingTimeAsync(string employeeId, DateTime start, DateTime end);
}

public sealed class WorkingTimeService : IWorkingTimeService
{
    private readonly IEmployeeWorkDayRepository _workDayRepository;
    private readonly IEmployeeAbsenceRepository _absenceRepository;

    public WorkingTimeService(
        IEmployeeWorkDayRepository workDayRepository,
        IEmployeeAbsenceRepository absenceRepository)
    {
        _workDayRepository = workDayRepository;
        _absenceRepository = absenceRepository;
    }

    public async Task<bool> IsWithinWorkingTimeAsync(string employeeId, DateTime start, DateTime end)
    {
        if (end <= start)
        {
            return false;
        }

        var date = DateOnly.FromDateTime(start);
        if (DateOnly.FromDateTime(end) != date)
        {
            // Bokningar över midnatt finns inte i domänen.
            return false;
        }

        var workDays = await _workDayRepository.GetByEmployeeAndRangeAsync(employeeId, date, date);
        var workDay = workDays.FirstOrDefault(item => item.Date == date);
        if (workDay == null)
        {
            return false;
        }

        var workStart = date.ToDateTime(TimeOnly.FromTimeSpan(workDay.StartTime));
        var workEnd = date.ToDateTime(TimeOnly.FromTimeSpan(workDay.EndTime));
        if (start < workStart || end > workEnd)
        {
            return false;
        }

        // ADR 0014: intervall som överlappar rasten är utanför arbetstid.
        if (workDay.BreakStart.HasValue &&
            start.TimeOfDay < workDay.BreakEnd!.Value &&
            end.TimeOfDay > workDay.BreakStart.Value)
        {
            return false;
        }

        return !await _absenceRepository.IsAbsentOnAsync(employeeId, date);
    }
}
