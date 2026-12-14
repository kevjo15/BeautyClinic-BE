using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Commands.OrganizationAdministration.UploadOrganizationLogo;

public sealed class UploadOrganizationLogoCommandHandler
    : IRequestHandler<UploadOrganizationLogoCommand, OperationResult<OrganizationProfileDTO>>
{
    private readonly IOrganizationAdministrationRepository _repository;
    private readonly IOrganizationAdministrationAuthorizationService _authorization;
    private readonly IAuditEventWriter _audit;
    private readonly IFileService _files;
    private readonly ILogger<UploadOrganizationLogoCommandHandler> _logger;

    public UploadOrganizationLogoCommandHandler(
        IOrganizationAdministrationRepository repository,
        IOrganizationAdministrationAuthorizationService authorization,
        IAuditEventWriter audit,
        IFileService files,
        ILogger<UploadOrganizationLogoCommandHandler> logger)
    {
        _repository = repository;
        _authorization = authorization;
        _audit = audit;
        _files = files;
        _logger = logger;
    }

    public async Task<OperationResult<OrganizationProfileDTO>> Handle(
        UploadOrganizationLogoCommand request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageOrganization();
        var organization = await _repository.GetOrganizationAsync(cancellationToken);
        if (organization is null)
            return OperationResult<OrganizationProfileDTO>.Failure(
                "Organization not found.", OperationFailureType.NotFound);

        var owner = new OrganizationLogoOwner(organization.TenantId, organization.Id);
        var previousPath = organization.LogoPath;
        var (newPath, _) = await _files.UploadOrganizationLogoAsync(
            owner, request.File, cancellationToken);
        organization.LogoPath = newPath;

        try
        {
            _audit.StageMandatory(new AuditEventDraft(
                AuditActions.OrganizationLogoUpdated,
                AuditTargetTypes.Organization,
                organization.Id.ToString(),
                AuditOutcome.Success));
            await _repository.SaveOrganizationAsync(organization, cancellationToken);
        }
        catch
        {
            organization.LogoPath = previousPath;
            await TryDeleteAsync(owner, newPath, CancellationToken.None);
            throw;
        }

        if (!string.IsNullOrWhiteSpace(previousPath) &&
            !string.Equals(previousPath, newPath, StringComparison.Ordinal))
            await TryDeleteAsync(owner, previousPath, CancellationToken.None);

        return OperationResult<OrganizationProfileDTO>.Success(
            await OrganizationProfileProjection.ToAdminDtoAsync(
                organization, _files, cancellationToken));
    }

    private async Task TryDeleteAsync(
        OrganizationLogoOwner owner,
        string path,
        CancellationToken cancellationToken)
    {
        try
        {
            await _files.DeleteOrganizationLogoAsync(owner, path, cancellationToken);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not clean up organization logo {LogoPath}", path);
        }
    }
}
