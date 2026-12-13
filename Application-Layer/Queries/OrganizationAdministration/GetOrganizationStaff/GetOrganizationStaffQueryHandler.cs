using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using MediatR;

namespace Application_Layer.Queries.OrganizationAdministration.GetOrganizationStaff;

public sealed class GetOrganizationStaffQueryHandler
    : IRequestHandler<GetOrganizationStaffQuery, IReadOnlyList<OrganizationStaffMemberDTO>>
{
    private readonly IOrganizationAdministrationRepository _repository;
    private readonly IOrganizationAdministrationAuthorizationService _authorization;

    public GetOrganizationStaffQueryHandler(
        IOrganizationAdministrationRepository repository,
        IOrganizationAdministrationAuthorizationService authorization)
    {
        _repository = repository;
        _authorization = authorization;
    }

    public Task<IReadOnlyList<OrganizationStaffMemberDTO>> Handle(
        GetOrganizationStaffQuery request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageOrganization();
        return _repository.GetStaffAsync(cancellationToken);
    }
}
