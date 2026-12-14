using Application_Layer.DTOs;
using MediatR;

namespace Application_Layer.Queries.OrganizationAdministration.GetOrganizationStaff;

public sealed record GetOrganizationStaffQuery : IRequest<IReadOnlyList<OrganizationStaffMemberDTO>>;
