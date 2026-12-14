using Application_Layer.DTOs;
using MediatR;

namespace Application_Layer.Queries.UserQueries.GetMyBusinessLocations;

public sealed record GetMyBusinessLocationsQuery
    : IRequest<IReadOnlyList<BusinessLocationOptionDTO>>;
