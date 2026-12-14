using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.OrganizationAdministration.SetEmployeeLocationMembership;

public sealed class SetEmployeeLocationMembershipCommandHandler
    : IRequestHandler<SetEmployeeLocationMembershipCommand, OperationResult>
{
    private readonly IOrganizationAdministrationRepository _repository;
    private readonly IOrganizationAdministrationAuthorizationService _authorization;
    private readonly IAuditEventWriter _audit;

    public SetEmployeeLocationMembershipCommandHandler(
        IOrganizationAdministrationRepository repository,
        IOrganizationAdministrationAuthorizationService authorization,
        IAuditEventWriter audit)
    {
        _repository = repository;
        _authorization = authorization;
        _audit = audit;
    }

    public async Task<OperationResult> Handle(
        SetEmployeeLocationMembershipCommand request,
        CancellationToken cancellationToken)
    {
        try
        {
            _authorization.EnsureCanManageOrganization();
        }
        catch (BusinessAccessDeniedException)
        {
            await _audit.AppendBestEffortAsync(CreateAuditDraft(request, AuditOutcome.Denied), cancellationToken);
            throw;
        }

        _audit.StageMandatory(CreateAuditDraft(request, AuditOutcome.Success));
        var result = await _repository.SetEmployeeLocationMembershipAsync(
            request.LocationId,
            request.UserId,
            request.IsAssigned,
            cancellationToken);

        if (result == ScopedMembershipMutation.NotFound)
        {
            _audit.DiscardStaged();
            return OperationResult.Failure(
                "Location or organization staff member not found.",
                OperationFailureType.NotFound);
        }

        if (result == ScopedMembershipMutation.NoChange)
        {
            _audit.DiscardStaged();
        }

        return OperationResult.Success();
    }

    private static AuditEventDraft CreateAuditDraft(
        SetEmployeeLocationMembershipCommand request,
        AuditOutcome outcome) => new(
        request.IsAssigned
            ? AuditActions.LocationMembershipGranted
            : AuditActions.LocationMembershipRevoked,
        AuditTargetTypes.LocationMembership,
        request.UserId,
        outcome,
        AuditMetadata.LocationMembership(request.LocationId));
}
