using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using MediatR;

namespace Application_Layer.Queries.OrganizationAdministration.GetManagedLocations;

public sealed class GetManagedLocationsQueryHandler
    : IRequestHandler<GetManagedLocationsQuery, IReadOnlyList<ManagedLocationDTO>>
{
    private readonly IOrganizationAdministrationRepository _repository;
    private readonly IOrganizationAdministrationAuthorizationService _authorization;

    public GetManagedLocationsQueryHandler(
        IOrganizationAdministrationRepository repository,
        IOrganizationAdministrationAuthorizationService authorization)
    {
        _repository = repository;
        _authorization = authorization;
    }

    public Task<IReadOnlyList<ManagedLocationDTO>> Handle(
        GetManagedLocationsQuery request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageOrganization();
        return _repository.GetLocationsAsync(cancellationToken);
    }
}
