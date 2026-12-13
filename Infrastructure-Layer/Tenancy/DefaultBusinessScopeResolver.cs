using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Tenancy;

public sealed class DefaultBusinessScopeResolver : IBusinessScopeResolver
{
    private readonly ElsaBeautyDbContext _database;
    private readonly DeploymentScopeOptions _deployment;

    public DefaultBusinessScopeResolver(
        ElsaBeautyDbContext database,
        DeploymentScopeOptions deployment)
    {
        _database = database;
        _deployment = deployment;
    }

    /// <summary>
    /// ADR 0023: driftsättningens egen klinik. Platsen slås upp via de
    /// konfigurerade slug:arna i stället för en inkompilerad identitet.
    /// </summary>
    public async Task<ResolvedBusinessScope?> ResolveDefaultAsync(
        string? userId,
        CancellationToken cancellationToken = default)
    {
        var defaultLocationId = await _database.Locations
            .AsNoTracking()
            .Where(location =>
                location.Tenant.Slug == _deployment.TenantSlug &&
                location.Organization.Slug == _deployment.OrganizationSlug &&
                location.IsDefault &&
                location.IsActive &&
                location.Organization.IsActive &&
                location.Tenant.IsActive)
            .Select(location => (Guid?)location.Id)
            .SingleOrDefaultAsync(cancellationToken);

        if (defaultLocationId is null)
        {
            return null;
        }

        return await ResolveAsync(
            userId,
            defaultLocationId.Value,
            requireStaffMembership: false,
            cancellationToken);
    }

    /// <summary>
    /// ADR 0023: en klinik kan ha flera filialer under samma adress. Besökaren
    /// pekar ut sin med platsens slug, men servern avgör om den finns, tillhör
    /// den här kliniken och är publicerad. En opublicerad plats är osynlig även
    /// för den som gissar rätt slug.
    /// </summary>
    public async Task<ResolvedBusinessScope?> ResolvePublicLocationAsync(
        string locationSlug,
        string? userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(locationSlug))
        {
            return null;
        }

        var slug = locationSlug.Trim().ToLowerInvariant();
        var locationId = await _database.Locations
            .AsNoTracking()
            .Where(location =>
                location.Tenant.Slug == _deployment.TenantSlug &&
                location.Organization.Slug == _deployment.OrganizationSlug &&
                location.Slug == slug &&
                location.IsPublic &&
                location.IsActive &&
                location.Organization.IsActive &&
                location.Tenant.IsActive)
            .Select(location => (Guid?)location.Id)
            .SingleOrDefaultAsync(cancellationToken);

        return locationId is null
            ? null
            : await ResolveAsync(
                userId,
                locationId.Value,
                requireStaffMembership: false,
                cancellationToken);
    }

    public Task<ResolvedBusinessScope?> ResolveLocationAsync(
        string userId,
        Guid locationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        return ResolveAsync(
            userId,
            locationId,
            requireStaffMembership: true,
            cancellationToken);
    }

    private async Task<ResolvedBusinessScope?> ResolveAsync(
        string? userId,
        Guid locationId,
        bool requireStaffMembership,
        CancellationToken cancellationToken)
    {
        var hierarchy = await _database.Locations
            .AsNoTracking()
            .Where(location =>
                location.Id == locationId &&
                location.Tenant.Slug == _deployment.TenantSlug &&
                location.Organization.Slug == _deployment.OrganizationSlug &&
                location.IsActive &&
                location.Organization.IsActive &&
                location.Tenant.IsActive)
            .Select(location => new
            {
                location.TenantId,
                location.OrganizationId,
                LocationId = location.Id
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (hierarchy == null)
        {
            return null;
        }

        TenantMembershipRole? tenantRole = null;
        OrganizationMembershipRole? organizationRole = null;
        LocationMembershipRole? locationRole = null;

        if (!string.IsNullOrWhiteSpace(userId))
        {
            tenantRole = await _database.TenantMemberships
                .AsNoTracking()
                .Where(membership =>
                    membership.TenantId == hierarchy.TenantId &&
                    membership.UserId == userId &&
                    membership.IsActive)
                .Select(membership => (TenantMembershipRole?)membership.Role)
                .SingleOrDefaultAsync(cancellationToken);

            organizationRole = await _database.OrganizationMemberships
                .AsNoTracking()
                .Where(membership =>
                    membership.TenantId == hierarchy.TenantId &&
                    membership.OrganizationId == hierarchy.OrganizationId &&
                    membership.UserId == userId &&
                    membership.IsActive)
                .Select(membership => (OrganizationMembershipRole?)membership.Role)
                .SingleOrDefaultAsync(cancellationToken);

            locationRole = await _database.LocationMemberships
                .AsNoTracking()
                .Where(membership =>
                    membership.TenantId == hierarchy.TenantId &&
                    membership.OrganizationId == hierarchy.OrganizationId &&
                    membership.LocationId == hierarchy.LocationId &&
                    membership.UserId == userId &&
                    membership.IsActive)
                .Select(membership => (LocationMembershipRole?)membership.Role)
                .SingleOrDefaultAsync(cancellationToken);
        }

        var resolved = new ResolvedBusinessScope(
            hierarchy.TenantId,
            hierarchy.OrganizationId,
            hierarchy.LocationId,
            userId,
            tenantRole,
            organizationRole,
            locationRole);

        return requireStaffMembership && !resolved.HasStaffMembership
            ? null
            : resolved;
    }
}
