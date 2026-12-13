using Application_Layer.DTOs;
using MediatR;

namespace Application_Layer.Queries.OrganizationAdministration.GetPublicOrganizationProfile;

public sealed record GetPublicOrganizationProfileQuery(
    string TenantSlug,
    string OrganizationSlug) : IRequest<PublicOrganizationProfileDTO?>;
