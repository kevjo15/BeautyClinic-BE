using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.AbsenceCommands.RemoveEmployeeAbsence;

public sealed class RemoveEmployeeAbsenceCommandHandler
    : IRequestHandler<RemoveEmployeeAbsenceCommand, OperationResult>
{
    private readonly IEmployeeAbsenceRepository _absenceRepository;
    private readonly IBookingAuthorizationService _authorization;
    private readonly IAuditEventWriter _audit;

    public RemoveEmployeeAbsenceCommandHandler(
        IEmployeeAbsenceRepository absenceRepository,
        IBookingAuthorizationService authorization,
        IAuditEventWriter audit)
    {
        _absenceRepository = absenceRepository;
        _authorization = authorization;
        _audit = audit;
    }

    public async Task<OperationResult> Handle(RemoveEmployeeAbsenceCommand request, CancellationToken cancellationToken)
    {
        try
        {
            _authorization.EnsureCanManageSchedule(request.EmployeeId);
        }
        catch (BusinessAccessDeniedException)
        {
            await _audit.AppendBestEffortAsync(new AuditEventDraft(
                AuditActions.AbsenceRemoved,
                AuditTargetTypes.EmployeeAbsence,
                request.EmployeeId,
                AuditOutcome.Denied,
                IncludeLocation: true), cancellationToken);
            throw;
        }

        var absence = await _absenceRepository.FindAsync(request.EmployeeId, request.AbsenceId);
        if (absence == null)
        {
            return OperationResult.Failure("Absence not found.", OperationFailureType.NotFound);
        }

        // Obligatorisk audit stage:as före borttaget — samma SaveChanges
        // persisterar bevis och mutation atomiskt (ADR 0011-mönstret).
        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.AbsenceRemoved,
            AuditTargetTypes.EmployeeAbsence,
            request.EmployeeId,
            AuditOutcome.Success,
            AuditMetadata.Absence(absence.FromDate, absence.ToDate),
            IncludeLocation: true));
        if (!await _absenceRepository.RemoveAsync(request.EmployeeId, request.AbsenceId))
        {
            // Raden försvann mellan find och remove — inget muterades, inget bevis.
            _audit.DiscardStaged();
            return OperationResult.Failure("Absence not found.", OperationFailureType.NotFound);
        }

        return OperationResult.Success();
    }
}
