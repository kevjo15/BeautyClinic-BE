using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using MediatR;

namespace Application_Layer.Queries.OrganizationAdministration.GetLocationReadiness;

public sealed class GetLocationReadinessQueryHandler
    : IRequestHandler<GetLocationReadinessQuery, LocationReadinessDTO?>
{
    private readonly IOrganizationAdministrationRepository _repository;
    private readonly IOrganizationAdministrationAuthorizationService _authorization;

    public GetLocationReadinessQueryHandler(
        IOrganizationAdministrationRepository repository,
        IOrganizationAdministrationAuthorizationService authorization)
    {
        _repository = repository;
        _authorization = authorization;
    }

    public async Task<LocationReadinessDTO?> Handle(
        GetLocationReadinessQuery request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageOrganization();
        return await _repository.GetLocationReadinessAsync(request.LocationId, cancellationToken);
    }
}
