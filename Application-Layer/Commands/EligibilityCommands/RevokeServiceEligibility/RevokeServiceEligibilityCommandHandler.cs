using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.EligibilityCommands.RevokeServiceEligibility;

public sealed class RevokeServiceEligibilityCommandHandler
    : IRequestHandler<RevokeServiceEligibilityCommand, OperationResult>
{
    private readonly IEmployeeServiceEligibilityRepository _eligibilityRepository;
    private readonly IBookingAuthorizationService _authorization;
    private readonly IAuditEventWriter _audit;

    public RevokeServiceEligibilityCommandHandler(
        IEmployeeServiceEligibilityRepository eligibilityRepository,
        IBookingAuthorizationService authorization,
        IAuditEventWriter audit)
    {
        _eligibilityRepository = eligibilityRepository;
        _authorization = authorization;
        _audit = audit;
    }

    public async Task<OperationResult> Handle(RevokeServiceEligibilityCommand request, CancellationToken cancellationToken)
    {
        try
        {
            _authorization.EnsureCanManageEligibility(request.EmployeeId);
        }
        catch (BusinessAccessDeniedException)
        {
            await _audit.AppendBestEffortAsync(new AuditEventDraft(
                AuditActions.EligibilityRevoked,
                AuditTargetTypes.EmployeeServiceEligibility,
                request.EmployeeId,
                AuditOutcome.Denied,
                AuditMetadata.Eligibility(request.ServiceId),
                IncludeLocation: true), cancellationToken);
            throw;
        }

        // Obligatorisk audit i samma SaveChanges som deaktiveringen.
        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.EligibilityRevoked,
            AuditTargetTypes.EmployeeServiceEligibility,
            request.EmployeeId,
            AuditOutcome.Success,
            AuditMetadata.Eligibility(request.ServiceId),
            IncludeLocation: true));

        if (!await _eligibilityRepository.RevokeAsync(request.EmployeeId, request.ServiceId))
        {
            // Ingen aktiv rad: inget muterades — kasta den stage:ade raden och
            // svara not-found (oskiljbart från okänd anställd/behandling).
            _audit.DiscardStaged();
            return OperationResult.Failure("Eligibility not found.", OperationFailureType.NotFound);
        }

        return OperationResult.Success();
    }
}
