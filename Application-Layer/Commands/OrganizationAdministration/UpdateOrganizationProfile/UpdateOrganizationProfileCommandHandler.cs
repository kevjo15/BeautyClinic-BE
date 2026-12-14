using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.OrganizationAdministration.UpdateOrganizationProfile;

public sealed class UpdateOrganizationProfileCommandHandler
    : IRequestHandler<UpdateOrganizationProfileCommand, OperationResult<OrganizationProfileDTO>>
{
    private readonly IOrganizationAdministrationRepository _repository;
    private readonly IOrganizationAdministrationAuthorizationService _authorization;
    private readonly IAuditEventWriter _audit;
    private readonly IFileService _files;

    public UpdateOrganizationProfileCommandHandler(
        IOrganizationAdministrationRepository repository,
        IOrganizationAdministrationAuthorizationService authorization,
        IAuditEventWriter audit,
        IFileService files)
    {
        _repository = repository;
        _authorization = authorization;
        _audit = audit;
        _files = files;
    }

    public async Task<OperationResult<OrganizationProfileDTO>> Handle(
        UpdateOrganizationProfileCommand request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageOrganization();
        var organization = await _repository.GetOrganizationAsync(cancellationToken);
        if (organization is null)
            return OperationResult<OrganizationProfileDTO>.Failure(
                "Organization not found.", OperationFailureType.NotFound);

        organization.Name = request.Name.Trim();
        organization.ContactEmail = Normalize(request.ContactEmail)?.ToLowerInvariant();
        organization.ContactPhone = Normalize(request.ContactPhone);

        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.OrganizationProfileUpdated,
            AuditTargetTypes.Organization,
            organization.Id.ToString(),
            AuditOutcome.Success));
        await _repository.SaveOrganizationAsync(organization, cancellationToken);
        return OperationResult<OrganizationProfileDTO>.Success(
            await OrganizationProfileProjection.ToAdminDtoAsync(
                organization, _files, cancellationToken));
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
