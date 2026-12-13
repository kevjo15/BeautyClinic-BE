using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Tenancy;

public sealed class BusinessLocationAccessReader : IBusinessLocationAccessReader
{
    private readonly ElsaBeautyDbContext _database;

    public BusinessLocationAccessReader(ElsaBeautyDbContext database)
    {
        _database = database;
    }

    public async Task<IReadOnlyList<BusinessLocationOptionDTO>> GetAccessibleLocationsAsync(
        Guid tenantId,
        Guid organizationId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        var hasTenantAccess = await _database.TenantMemberships
            .AsNoTracking()
            .AnyAsync(membership =>
                membership.TenantId == tenantId &&
                membership.UserId == userId &&
                membership.IsActive &&
                (membership.Role == TenantMembershipRole.Owner ||
                 membership.Role == TenantMembershipRole.Administrator),
                cancellationToken);

        var hasOrganizationAccess = hasTenantAccess || await _database.OrganizationMemberships
            .AsNoTracking()
            .AnyAsync(membership =>
                membership.TenantId == tenantId &&
                membership.OrganizationId == organizationId &&
                membership.UserId == userId &&
                membership.IsActive &&
                membership.Role == OrganizationMembershipRole.Administrator,
                cancellationToken);

        var locations = _database.Locations
            .AsNoTracking()
            .Where(location =>
                location.TenantId == tenantId &&
                location.OrganizationId == organizationId &&
                location.IsActive &&
                location.Organization.IsActive &&
                location.Tenant.IsActive);

        if (!hasOrganizationAccess)
        {
            locations = locations.Where(location =>
                _database.LocationMemberships.Any(membership =>
                    membership.TenantId == tenantId &&
                    membership.OrganizationId == organizationId &&
                    membership.LocationId == location.Id &&
                    membership.UserId == userId &&
                    membership.IsActive));
        }

        return await locations
            .OrderByDescending(location => location.IsDefault)
            .ThenBy(location => location.Name)
            .Select(location => new BusinessLocationOptionDTO(
                location.Id,
                location.Name,
                location.Slug,
                location.TimeZoneId))
            .ToListAsync(cancellationToken);
    }
}
