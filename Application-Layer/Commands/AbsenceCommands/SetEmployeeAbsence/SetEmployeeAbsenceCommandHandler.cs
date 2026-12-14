using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.AbsenceCommands.SetEmployeeAbsence;

public sealed class SetEmployeeAbsenceCommandHandler
    : IRequestHandler<SetEmployeeAbsenceCommand, OperationResult>
{
    private readonly IEmployeeAbsenceRepository _absenceRepository;
    private readonly ILocationStaffRepository _locationStaffRepository;
    private readonly IBookingAuthorizationService _authorization;
    private readonly IAuditEventWriter _audit;

    public SetEmployeeAbsenceCommandHandler(
        IEmployeeAbsenceRepository absenceRepository,
        ILocationStaffRepository locationStaffRepository,
        IBookingAuthorizationService authorization,
        IAuditEventWriter audit)
    {
        _absenceRepository = absenceRepository;
        _locationStaffRepository = locationStaffRepository;
        _authorization = authorization;
        _audit = audit;
    }

    public async Task<OperationResult> Handle(SetEmployeeAbsenceCommand request, CancellationToken cancellationToken)
    {
        try
        {
            // Samma regel som scheman: admins, Location Manager eller den
            // anställda själv — self-service-frånvaro är poängen (ADR 0013).
            _authorization.EnsureCanManageSchedule(request.EmployeeId);
        }
        catch (BusinessAccessDeniedException)
        {
            await _audit.AppendBestEffortAsync(new AuditEventDraft(
                AuditActions.AbsenceSet,
                AuditTargetTypes.EmployeeAbsence,
                request.EmployeeId,
                AuditOutcome.Denied,
                IncludeLocation: true), cancellationToken);
            throw;
        }

        if (!await _locationStaffRepository.IsActiveEmployeeAsync(request.EmployeeId))
        {
            return OperationResult.Failure("Employee not found.", OperationFailureType.NotFound);
        }

        if (!SchedulingInputParser.TryParseDate(request.From, out var from) ||
            !SchedulingInputParser.TryParseDate(request.To, out var to))
            return OperationResult.Failure("Ogiltigt datumformat. Använd yyyy-MM-dd.");

        if (to < from)
            return OperationResult.Failure("Slutdatum måste vara efter startdatum.");

        if (SchedulingInputParser.InclusiveDayCount(from, to) > 366)
            return OperationResult.Failure("Max 366 dagar per frånvaroperiod.");

        if (await _absenceRepository.HasOverlapAsync(request.EmployeeId, from, to))
        {
            return OperationResult.Failure(
                "Frånvaroperioden överlappar en befintlig period.",
                OperationFailureType.Conflict);
        }

        // Obligatorisk audit i samma SaveChanges som frånvaroraden (ADR 0011).
        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.AbsenceSet,
            AuditTargetTypes.EmployeeAbsence,
            request.EmployeeId,
            AuditOutcome.Success,
            AuditMetadata.Absence(from, to),
            IncludeLocation: true));
        await _absenceRepository.AddAsync(request.EmployeeId, from, to);
        return OperationResult.Success();
    }
}
