using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.WorkDayCommands.GenerateWorkDays;

public class GenerateWorkDaysCommandHandler : IRequestHandler<GenerateWorkDaysCommand, OperationResult>
{
    private readonly IEmployeeWorkDayRepository _workDayRepository;
    private readonly IEmployeeScheduleRepository _scheduleRepository;
    private readonly IBookingAuthorizationService _authorization;
    private readonly ILocationStaffRepository _locationStaffRepository;
    private readonly IAuditEventWriter _audit;

    /// <summary>Ett år framåt. Se kommentaren vid kontrollen nedan.</summary>
    private const int MaxGeneratedDays = 366;

    public GenerateWorkDaysCommandHandler(
        IEmployeeWorkDayRepository workDayRepository,
        IEmployeeScheduleRepository scheduleRepository,
        IBookingAuthorizationService authorization,
        ILocationStaffRepository locationStaffRepository,
        IAuditEventWriter audit)
    {
        _workDayRepository = workDayRepository;
        _scheduleRepository = scheduleRepository;
        _authorization = authorization;
        _locationStaffRepository = locationStaffRepository;
        _audit = audit;
    }

    public async Task<OperationResult> Handle(GenerateWorkDaysCommand request, CancellationToken cancellationToken)
    {
        try
        {
            _authorization.EnsureCanManageSchedule(request.EmployeeId);
        }
        catch (BusinessAccessDeniedException)
        {
            await _audit.AppendBestEffortAsync(new AuditEventDraft(
                AuditActions.WorkDaysGenerated,
                AuditTargetTypes.EmployeeSchedule,
                request.EmployeeId,
                AuditOutcome.Denied,
                IncludeLocation: true), cancellationToken);
            throw;
        }
        if (!await _locationStaffRepository.IsActiveEmployeeAsync(request.EmployeeId))
        {
            return OperationResult.Failure(
                "Employee not found.",
                OperationFailureType.NotFound);
        }

        if (!SchedulingInputParser.TryParseDate(request.Dto.From, out var from) ||
            !SchedulingInputParser.TryParseDate(request.Dto.To, out var to))
            return OperationResult.Failure("Ogiltigt datumformat. Använd yyyy-MM-dd.");

        if (to < from)
            return OperationResult.Failure("Slutdatum måste vara efter startdatum.");

        // Taket är en gräns mot orimliga anrop, inte mot vanlig planering. Nittio
        // dagar visade sig ligga precis under ett kvartal, så "tre månader" i
        // gränssnittet avvisades — vilket såg ut som att funktionen inte gjorde
        // något. Ett år räcker för hur långt fram en salong planerar.
        if (SchedulingInputParser.InclusiveDayCount(from, to) > MaxGeneratedDays)
            return OperationResult.Failure(
                $"Du kan fylla högst {MaxGeneratedDays} dagar åt gången.");

        var schedules = await _scheduleRepository.GetByEmployeeIdAsync(request.EmployeeId);
        if (schedules.Count == 0)
            return OperationResult.Failure("Inget basschema finns. Skapa ett basschema först.");

        var scheduleByDay = schedules.ToDictionary(s => s.DayOfWeek);
        var workDays = new List<EmployeeWorkDayModel>();

        for (var date = from; date <= to; date = date.AddDays(1))
        {
            if (!scheduleByDay.TryGetValue(date.DayOfWeek, out var daySchedule))
                continue;

            workDays.Add(new EmployeeWorkDayModel
            {
                Id = Guid.NewGuid(),
                EmployeeId = request.EmployeeId,
                Date = date,
                StartTime = daySchedule.StartTime,
                EndTime = daySchedule.EndTime,
                BreakStart = daySchedule.BreakStart,
                BreakEnd = daySchedule.BreakEnd,
            });
        }

        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.WorkDaysGenerated,
            AuditTargetTypes.EmployeeSchedule,
            request.EmployeeId,
            AuditOutcome.Success,
            AuditMetadata.WorkDays(from, to, workDays.Count),
            IncludeLocation: true));
        await _workDayRepository.SetWorkDaysForRangeAsync(request.EmployeeId, from, to, workDays);
        return OperationResult.Success();
    }
}
