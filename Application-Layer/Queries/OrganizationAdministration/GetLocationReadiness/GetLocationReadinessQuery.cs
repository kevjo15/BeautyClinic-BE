using Application_Layer.DTOs;
using MediatR;

namespace Application_Layer.Queries.OrganizationAdministration.GetLocationReadiness;

public sealed record GetLocationReadinessQuery(Guid LocationId) : IRequest<LocationReadinessDTO?>;
