using Application_Layer.Common;
using Application_Layer.Interfaces;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Tenancy;

public sealed class BusinessContextReader : IBusinessContextReader
{
    private readonly ElsaBeautyDbContext _database;

    public BusinessContextReader(ElsaBeautyDbContext database)
    {
        _database = database;
    }

    public Task<BusinessHierarchySnapshot?> GetActiveHierarchyAsync(
        BusinessScopeCoordinates coordinates,
        CancellationToken cancellationToken = default)
    {
        return _database.Locations
            .AsNoTracking()
            .Where(location =>
                location.TenantId == coordinates.TenantId &&
                location.OrganizationId == coordinates.OrganizationId &&
                location.Id == coordinates.LocationId &&
                location.IsActive &&
                location.Organization.IsActive &&
                location.Tenant.IsActive)
            .Select(location => new BusinessHierarchySnapshot(
                location.TenantId,
                location.Tenant.Name,
                location.Tenant.Slug,
                location.OrganizationId,
                location.Organization.Name,
                location.Organization.Slug,
                location.Id,
                location.Name,
                location.Slug,
                location.TimeZoneId))
            .SingleOrDefaultAsync(cancellationToken);
    }
}
