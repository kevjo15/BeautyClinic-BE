using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using MediatR;

namespace Application_Layer.Queries.OrganizationAdministration.GetOrganizationProfile;

public sealed class GetOrganizationProfileQueryHandler
    : IRequestHandler<GetOrganizationProfileQuery, OrganizationProfileDTO>
{
    private readonly IOrganizationAdministrationRepository _repository;
    private readonly IOrganizationAdministrationAuthorizationService _authorization;
    private readonly IFileService _files;

    public GetOrganizationProfileQueryHandler(
        IOrganizationAdministrationRepository repository,
        IOrganizationAdministrationAuthorizationService authorization,
        IFileService files)
    {
        _repository = repository;
        _authorization = authorization;
        _files = files;
    }

    public async Task<OrganizationProfileDTO> Handle(
        GetOrganizationProfileQuery request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageOrganization();
        var organization = await _repository.GetOrganizationAsync(cancellationToken)
            ?? throw new BusinessScopeUnavailableException("The organization no longer exists.");
        return await OrganizationProfileProjection.ToAdminDtoAsync(
            organization, _files, cancellationToken);
    }
}
