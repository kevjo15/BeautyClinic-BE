using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.ScheduleCommands.SetEmployeeSchedule
{
    public class SetEmployeeScheduleCommandHandler : IRequestHandler<SetEmployeeScheduleCommand, OperationResult>
    {
        private readonly IEmployeeScheduleRepository _scheduleRepository;
        private readonly IBookingAuthorizationService _authorization;
        private readonly ILocationStaffRepository _locationStaffRepository;
        private readonly IAuditEventWriter _audit;

        public SetEmployeeScheduleCommandHandler(
            IEmployeeScheduleRepository scheduleRepository,
            IBookingAuthorizationService authorization,
            ILocationStaffRepository locationStaffRepository,
            IAuditEventWriter audit)
        {
            _scheduleRepository = scheduleRepository;
            _authorization = authorization;
            _locationStaffRepository = locationStaffRepository;
            _audit = audit;
        }

        public async Task<OperationResult> Handle(SetEmployeeScheduleCommand request, CancellationToken cancellationToken)
        {
            try
            {
                _authorization.EnsureCanManageSchedule(request.EmployeeId);
            }
            catch (BusinessAccessDeniedException)
            {
                await _audit.AppendBestEffortAsync(new AuditEventDraft(
                    AuditActions.ScheduleSet,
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

            var hasDuplicateDay = request.Schedule
                .GroupBy(s => s.DayOfWeek)
                .Any(g => g.Count() > 1);

            if (hasDuplicateDay)
                return OperationResult.Failure("Schedule cannot contain duplicate days.");

            foreach (var day in request.Schedule)
            {
                if (!SchedulingInputParser.IsValidTimeOfDay(day.StartTime) ||
                    !SchedulingInputParser.IsValidTimeOfDay(day.EndTime) ||
                    day.EndTime <= day.StartTime)
                    return OperationResult.Failure("Arbetstid måste vara ett giltigt intervall inom samma dag.");

                // ADR 0014: rasten måste ligga helt inom arbetsfönstret.
                if (day.BreakStart.HasValue != day.BreakEnd.HasValue)
                    return OperationResult.Failure("Både raststart och rastslut krävs.");
                if (day.BreakStart.HasValue &&
                    (!SchedulingInputParser.IsValidTimeOfDay(day.BreakStart.Value) ||
                     !SchedulingInputParser.IsValidTimeOfDay(day.BreakEnd!.Value) ||
                     day.BreakStart <= day.StartTime ||
                     day.BreakEnd >= day.EndTime ||
                     day.BreakEnd <= day.BreakStart))
                    return OperationResult.Failure("Rasten måste ligga inom arbetstiden.");
            }

            var scheduleModels = request.Schedule.Select(s => new EmployeeScheduleModel
            {
                Id = Guid.NewGuid(),
                EmployeeId = request.EmployeeId,
                DayOfWeek = s.DayOfWeek,
                StartTime = s.StartTime,
                EndTime = s.EndTime,
                BreakStart = s.BreakStart,
                BreakEnd = s.BreakEnd
            }).ToList();

            _audit.StageMandatory(new AuditEventDraft(
                AuditActions.ScheduleSet,
                AuditTargetTypes.EmployeeSchedule,
                request.EmployeeId,
                AuditOutcome.Success,
                AuditMetadata.Schedule(scheduleModels.Count),
                IncludeLocation: true));
            await _scheduleRepository.SetScheduleAsync(request.EmployeeId, scheduleModels);
            return OperationResult.Success();
        }
    }
}
