using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.EligibilityCommands.GrantServiceEligibility;

public sealed class GrantServiceEligibilityCommandHandler
    : IRequestHandler<GrantServiceEligibilityCommand, OperationResult>
{
    private readonly IEmployeeServiceEligibilityRepository _eligibilityRepository;
    private readonly IServiceRepository _serviceRepository;
    private readonly ILocationStaffRepository _locationStaffRepository;
    private readonly IBookingAuthorizationService _authorization;
    private readonly IAuditEventWriter _audit;

    public GrantServiceEligibilityCommandHandler(
        IEmployeeServiceEligibilityRepository eligibilityRepository,
        IServiceRepository serviceRepository,
        ILocationStaffRepository locationStaffRepository,
        IBookingAuthorizationService authorization,
        IAuditEventWriter audit)
    {
        _eligibilityRepository = eligibilityRepository;
        _serviceRepository = serviceRepository;
        _locationStaffRepository = locationStaffRepository;
        _authorization = authorization;
        _audit = audit;
    }

    public async Task<OperationResult> Handle(GrantServiceEligibilityCommand request, CancellationToken cancellationToken)
    {
        try
        {
            _authorization.EnsureCanManageEligibility(request.EmployeeId);
        }
        catch (BusinessAccessDeniedException)
        {
            await _audit.AppendBestEffortAsync(new AuditEventDraft(
                AuditActions.EligibilityGranted,
                AuditTargetTypes.EmployeeServiceEligibility,
                request.EmployeeId,
                AuditOutcome.Denied,
                AuditMetadata.Eligibility(request.ServiceId),
                IncludeLocation: true), cancellationToken);
            throw;
        }

        if (!await _locationStaffRepository.IsActiveEmployeeAsync(request.EmployeeId))
        {
            return OperationResult.Failure("Employee not found.", OperationFailureType.NotFound);
        }

        // Scopad uppslagning: en behandling utanför organisationen är osynlig.
        var service = await _serviceRepository.GetServiceByIdAsync(request.ServiceId);
        if (service == null)
        {
            return OperationResult.Failure("Service not found.", OperationFailureType.NotFound);
        }

        // Obligatorisk audit (ADR 0011): raden stage:as före mutationen och
        // persisteras i samma SaveChanges som grant-raden.
        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.EligibilityGranted,
            AuditTargetTypes.EmployeeServiceEligibility,
            request.EmployeeId,
            AuditOutcome.Success,
            AuditMetadata.Eligibility(request.ServiceId),
            IncludeLocation: true));

        if (!await _eligibilityRepository.GrantAsync(request.EmployeeId, request.ServiceId))
        {
            // Redan aktiv: idempotent framgång, men ingen mutation — kasta bort
            // den stage:ade raden så inget falskt grant-bevis skrivs.
            _audit.DiscardStaged();
        }

        return OperationResult.Success();
    }
}
