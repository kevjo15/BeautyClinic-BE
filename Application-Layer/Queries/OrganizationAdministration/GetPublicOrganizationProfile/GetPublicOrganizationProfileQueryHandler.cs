using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using MediatR;

namespace Application_Layer.Queries.OrganizationAdministration.GetPublicOrganizationProfile;

public sealed class GetPublicOrganizationProfileQueryHandler
    : IRequestHandler<GetPublicOrganizationProfileQuery, PublicOrganizationProfileDTO?>
{
    private readonly IOrganizationAdministrationRepository _repository;
    private readonly IFileService _files;

    public GetPublicOrganizationProfileQueryHandler(
        IOrganizationAdministrationRepository repository,
        IFileService files)
    {
        _repository = repository;
        _files = files;
    }

    public async Task<PublicOrganizationProfileDTO?> Handle(
        GetPublicOrganizationProfileQuery request,
        CancellationToken cancellationToken)
    {
        var result = await _repository.GetPublicProfileAsync(
            request.TenantSlug.Trim().ToLowerInvariant(),
            request.OrganizationSlug.Trim().ToLowerInvariant(),
            cancellationToken);
        return result is null
            ? null
            : await OrganizationProfileProjection.ToPublicDtoAsync(
                result.Value.Organization,
                result.Value.Locations,
                _files,
                cancellationToken);
    }
}
