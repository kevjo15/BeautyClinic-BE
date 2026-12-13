using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using MediatR;

namespace Application_Layer.Queries.UserQueries.GetMyBusinessContext;

public sealed class GetMyBusinessContextQueryHandler
    : IRequestHandler<GetMyBusinessContextQuery, BusinessContextDTO>
{
    private readonly IBusinessScopeAccessor _scopeAccessor;
    private readonly IBusinessContextReader _contextReader;

    public GetMyBusinessContextQueryHandler(
        IBusinessScopeAccessor scopeAccessor,
        IBusinessContextReader contextReader)
    {
        _scopeAccessor = scopeAccessor;
        _contextReader = contextReader;
    }

    public async Task<BusinessContextDTO> Handle(
        GetMyBusinessContextQuery request,
        CancellationToken cancellationToken)
    {
        var scope = _scopeAccessor.Current;
        var coordinates = new BusinessScopeCoordinates(
            scope.TenantId,
            scope.OrganizationId,
            scope.LocationId);
        var hierarchy = await _contextReader.GetActiveHierarchyAsync(
            coordinates,
            cancellationToken)
            ?? throw new BusinessScopeUnavailableException(
                "The active business hierarchy is no longer available.");

        return new BusinessContextDTO(
            new BusinessContextTenantDTO(
                hierarchy.TenantId,
                hierarchy.TenantName,
                hierarchy.TenantSlug),
            new BusinessContextOrganizationDTO(
                hierarchy.OrganizationId,
                hierarchy.OrganizationName,
                hierarchy.OrganizationSlug),
            new BusinessContextLocationDTO(
                hierarchy.LocationId,
                hierarchy.LocationName,
                hierarchy.LocationSlug,
                hierarchy.TimeZoneId),
            new BusinessContextMembershipsDTO(
                scope.TenantRole?.ToString(),
                scope.OrganizationRole?.ToString(),
                scope.LocationRole?.ToString()));
    }
}
