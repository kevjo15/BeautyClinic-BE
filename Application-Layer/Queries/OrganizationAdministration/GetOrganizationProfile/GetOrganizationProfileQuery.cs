using Application_Layer.DTOs;
using MediatR;

namespace Application_Layer.Queries.OrganizationAdministration.GetOrganizationProfile;

public sealed record GetOrganizationProfileQuery : IRequest<OrganizationProfileDTO>;
