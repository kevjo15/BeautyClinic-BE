using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using MediatR;

namespace Application_Layer.Queries.UserQueries.GetMyBusinessLocations;

public sealed class GetMyBusinessLocationsQueryHandler
    : IRequestHandler<GetMyBusinessLocationsQuery, IReadOnlyList<BusinessLocationOptionDTO>>
{
    private readonly IBusinessScopeAccessor _scopeAccessor;
    private readonly IBusinessLocationAccessReader _locationAccessReader;

    public GetMyBusinessLocationsQueryHandler(
        IBusinessScopeAccessor scopeAccessor,
        IBusinessLocationAccessReader locationAccessReader)
    {
        _scopeAccessor = scopeAccessor;
        _locationAccessReader = locationAccessReader;
    }

    public Task<IReadOnlyList<BusinessLocationOptionDTO>> Handle(
        GetMyBusinessLocationsQuery request,
        CancellationToken cancellationToken)
    {
        var scope = _scopeAccessor.Current;
        if (string.IsNullOrWhiteSpace(scope.UserId))
        {
            throw new BusinessAccessDeniedException(
                "An authenticated user is required to list business locations.");
        }

        return _locationAccessReader.GetAccessibleLocationsAsync(
            scope.TenantId,
            scope.OrganizationId,
            scope.UserId,
            cancellationToken);
    }
}
