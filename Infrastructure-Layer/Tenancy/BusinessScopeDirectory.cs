using Application_Layer.Common;
using Application_Layer.Interfaces;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Tenancy;

public sealed class BusinessScopeDirectory : IBusinessScopeDirectory
{
    private readonly ElsaBeautyDbContext _database;

    public BusinessScopeDirectory(ElsaBeautyDbContext database)
    {
        _database = database;
    }

    public async Task<IReadOnlyList<BusinessScopeCoordinates>> GetActiveLocationScopesAsync(
        CancellationToken cancellationToken = default)
    {
        return await _database.Locations
            .AsNoTracking()
            .Where(location =>
                location.IsActive &&
                location.Organization.IsActive &&
                location.Tenant.IsActive)
            .OrderBy(location => location.TenantId)
            .ThenBy(location => location.OrganizationId)
            .ThenBy(location => location.Id)
            .Select(location => new BusinessScopeCoordinates(
                location.TenantId,
                location.OrganizationId,
                location.Id))
            .ToListAsync(cancellationToken);
    }
}
