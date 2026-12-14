using Application_Layer.DTOs;
using MediatR;

namespace Application_Layer.Queries.OrganizationAdministration.GetManagedLocations;

public sealed record GetManagedLocationsQuery : IRequest<IReadOnlyList<ManagedLocationDTO>>;
