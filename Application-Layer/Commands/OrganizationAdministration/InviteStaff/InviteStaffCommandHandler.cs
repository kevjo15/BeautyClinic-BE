using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Commands.OrganizationAdministration.InviteStaff;

public sealed class InviteStaffCommandHandler
    : IRequestHandler<InviteStaffCommand, OperationResult<StaffInvitationResultDTO>>
{
    private readonly IOrganizationAdministrationRepository _repository;
    private readonly IOrganizationAdministrationAuthorizationService _authorization;
    private readonly IStaffIdentityService _identity;
    private readonly IStaffInvitationEmailService _email;
    private readonly IApplicationTransactionManager _transactions;
    private readonly IAuditEventWriter _audit;
    private readonly ILogger<InviteStaffCommandHandler> _logger;

    public InviteStaffCommandHandler(
        IOrganizationAdministrationRepository repository,
        IOrganizationAdministrationAuthorizationService authorization,
        IStaffIdentityService identity,
        IStaffInvitationEmailService email,
        IApplicationTransactionManager transactions,
        IAuditEventWriter audit,
        ILogger<InviteStaffCommandHandler> logger)
    {
        _repository = repository;
        _authorization = authorization;
        _identity = identity;
        _email = email;
        _transactions = transactions;
        _audit = audit;
        _logger = logger;
    }

    public async Task<OperationResult<StaffInvitationResultDTO>> Handle(
        InviteStaffCommand request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageOrganization();
        var readiness = await _repository.GetLocationReadinessAsync(
            request.LocationId, cancellationToken);
        if (readiness == null)
        {
            return OperationResult<StaffInvitationResultDTO>.Failure(
                "Location not found.", OperationFailureType.NotFound);
        }

        StaffIdentityProvisioning provisioning;
        await using (var transaction = await _transactions.BeginAsync(
            ApplicationTransactionIsolation.Serializable, cancellationToken))
        {
            var identityResult = await _identity.ProvisionStaffAsync(
                request.Email,
                request.FirstName,
                request.LastName,
                request.Role,
                cancellationToken);
            if (!identityResult.Successful || identityResult.Data == null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return OperationResult<StaffInvitationResultDTO>.Failure(
                    identityResult.Error ?? "Staff identity could not be provisioned.",
                    identityResult.FailureType ?? OperationFailureType.Validation);
            }

            provisioning = identityResult.Data;
            var membership = await _repository.EnsureInvitedStaffMembershipAsync(
                request.LocationId,
                provisioning.UserId,
                request.Role,
                cancellationToken);
            if (membership == ScopedMembershipMutation.NotFound)
            {
                await transaction.RollbackAsync(cancellationToken);
                return OperationResult<StaffInvitationResultDTO>.Failure(
                    "Location not found.", OperationFailureType.NotFound);
            }

            await _audit.AppendRequiredAsync(new AuditEventDraft(
                AuditActions.StaffAccessProvisioned,
                AuditTargetTypes.ApplicationUser,
                provisioning.UserId,
                AuditOutcome.Success,
                AuditMetadata.StaffInvitation(request.LocationId, request.Role.ToString())),
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        var emailSent = await TrySendEmailAsync(provisioning, readiness.LocationName, cancellationToken);
        return OperationResult<StaffInvitationResultDTO>.Success(
            new StaffInvitationResultDTO(emailSent));
    }

    private async Task<bool> TrySendEmailAsync(
        StaffIdentityProvisioning provisioning,
        string locationName,
        CancellationToken cancellationToken)
    {
        try
        {
            if (provisioning.Delivery == StaffIdentityDelivery.Invitation)
            {
                await _email.SendInvitationAsync(
                    provisioning.Email,
                    provisioning.FirstName,
                    provisioning.UserId,
                    provisioning.Token!,
                    locationName,
                    cancellationToken);
            }
            else
            {
                await _email.SendAccessGrantedAsync(
                    provisioning.Email,
                    provisioning.FirstName,
                    locationName,
                    cancellationToken);
            }

            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(
                exception,
                "Staff access was provisioned for user {UserId}, but invitation delivery failed",
                provisioning.UserId);
            return false;
        }
    }
}
