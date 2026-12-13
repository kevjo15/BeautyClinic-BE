using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.WorkDayCommands.SetWorkDays;

public class SetWorkDaysCommandHandler : IRequestHandler<SetWorkDaysCommand, OperationResult>
{
    private readonly IEmployeeWorkDayRepository _workDayRepository;
    private readonly IBookingAuthorizationService _authorization;
    private readonly ILocationStaffRepository _locationStaffRepository;
    private readonly IAuditEventWriter _audit;

    public SetWorkDaysCommandHandler(
        IEmployeeWorkDayRepository workDayRepository,
        IBookingAuthorizationService authorization,
        ILocationStaffRepository locationStaffRepository,
        IAuditEventWriter audit)
    {
        _workDayRepository = workDayRepository;
        _authorization = authorization;
        _locationStaffRepository = locationStaffRepository;
        _audit = audit;
    }

    public async Task<OperationResult> Handle(SetWorkDaysCommand request, CancellationToken cancellationToken)
    {
        try
        {
            _authorization.EnsureCanManageSchedule(request.EmployeeId);
        }
        catch (BusinessAccessDeniedException)
        {
            await _audit.AppendBestEffortAsync(new AuditEventDraft(
                AuditActions.WorkDaysSet,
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

        if (SchedulingInputParser.InclusiveDayCount(from, to) > 90)
            return OperationResult.Failure("Max 90 dagar per anrop.");

        var workDays = new List<EmployeeWorkDayModel>();
        var dates = new HashSet<DateOnly>();
        foreach (var dto in request.Dto.WorkDays)
        {
            if (!SchedulingInputParser.TryParseDate(dto.Date, out var date))
                return OperationResult.Failure($"Ogiltigt datum: {dto.Date}");

            if (!dates.Add(date))
                return OperationResult.Failure($"Datumet {dto.Date} förekommer mer än en gång.");

            if (date < from || date > to)
                return OperationResult.Failure($"Datumet {dto.Date} är utanför det angivna intervallet.");

            if (!SchedulingInputParser.TryParseTimeOfDay(dto.StartTime, out var start) ||
                !SchedulingInputParser.TryParseTimeOfDay(dto.EndTime, out var end))
                return OperationResult.Failure($"Ogiltig tid för {dto.Date}.");

            if (end <= start)
                return OperationResult.Failure($"Sluttid måste vara efter starttid för {dto.Date}.");

            // ADR 0014: valfri rast; måste ligga helt inom arbetsfönstret.
            TimeSpan? breakStart = null;
            TimeSpan? breakEnd = null;
            var hasBreakStart = !string.IsNullOrWhiteSpace(dto.BreakStart);
            var hasBreakEnd = !string.IsNullOrWhiteSpace(dto.BreakEnd);
            if (hasBreakStart != hasBreakEnd)
                return OperationResult.Failure($"Både raststart och rastslut krävs för {dto.Date}.");
            if (hasBreakStart)
            {
                if (!SchedulingInputParser.TryParseTimeOfDay(dto.BreakStart, out var parsedBreakStart) ||
                    !SchedulingInputParser.TryParseTimeOfDay(dto.BreakEnd, out var parsedBreakEnd))
                    return OperationResult.Failure($"Ogiltig rasttid för {dto.Date}.");
                if (parsedBreakStart <= start || parsedBreakEnd >= end || parsedBreakEnd <= parsedBreakStart)
                    return OperationResult.Failure($"Rasten måste ligga inom arbetstiden för {dto.Date}.");
                breakStart = parsedBreakStart;
                breakEnd = parsedBreakEnd;
            }

            workDays.Add(new EmployeeWorkDayModel
            {
                Id = Guid.NewGuid(),
                EmployeeId = request.EmployeeId,
                Date = date,
                StartTime = start,
                EndTime = end,
                BreakStart = breakStart,
                BreakEnd = breakEnd,
            });
        }

        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.WorkDaysSet,
            AuditTargetTypes.EmployeeSchedule,
            request.EmployeeId,
            AuditOutcome.Success,
            AuditMetadata.WorkDays(from, to, workDays.Count),
            IncludeLocation: true));
        await _workDayRepository.SetWorkDaysForRangeAsync(request.EmployeeId, from, to, workDays);
        return OperationResult.Success();
    }
}
