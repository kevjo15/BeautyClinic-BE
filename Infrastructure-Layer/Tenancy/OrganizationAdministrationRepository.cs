using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Tenancy;

public sealed class OrganizationAdministrationRepository
    : IOrganizationAdministrationRepository
{
    private readonly ElsaBeautyDbContext _database;
    private readonly IBusinessScopeAccessor _scopeAccessor;
    private readonly DeploymentScopeOptions _deployment;

    public OrganizationAdministrationRepository(
        ElsaBeautyDbContext database,
        IBusinessScopeAccessor scopeAccessor,
        DeploymentScopeOptions deployment)
    {
        _database = database;
        _scopeAccessor = scopeAccessor;
        _deployment = deployment;
    }

    public async Task<IReadOnlyList<ManagedLocationDTO>> GetLocationsAsync(
        CancellationToken cancellationToken = default)
    {
        var scope = _scopeAccessor.Current;
        return await _database.Locations
            .AsNoTracking()
            .Where(location =>
                location.TenantId == scope.TenantId &&
                location.OrganizationId == scope.OrganizationId)
            .OrderByDescending(location => location.IsDefault)
            .ThenBy(location => location.Name)
            .Select(location => new ManagedLocationDTO(
                location.Id,
                location.Name,
                location.Slug,
                location.TimeZoneId,
                location.AddressLine1,
                location.AddressLine2,
                location.PostalCode,
                location.City,
                location.CountryCode,
                location.ContactEmail,
                location.ContactPhone,
                location.VisitInstructions,
                location.IsPublic,
                location.IsDefault,
                location.IsActive,
                _database.LocationMemberships.Count(membership =>
                    membership.TenantId == scope.TenantId &&
                    membership.OrganizationId == scope.OrganizationId &&
                    membership.LocationId == location.Id &&
                    membership.IsActive &&
                    membership.Role == LocationMembershipRole.Employee &&
                    _database.Users.Any(user =>
                        user.Id == membership.UserId &&
                        user.EmailConfirmed &&
                        !user.IsDeleted))))
            .ToListAsync(cancellationToken);
    }

    public Task<OrganizationModel?> GetOrganizationAsync(
        CancellationToken cancellationToken = default)
    {
        var scope = _scopeAccessor.Current;
        return _database.Organizations.SingleOrDefaultAsync(
            organization =>
                organization.TenantId == scope.TenantId &&
                organization.Id == scope.OrganizationId,
            cancellationToken);
    }

    public Task<LocationModel?> GetLocationAsync(
        Guid locationId,
        CancellationToken cancellationToken = default)
    {
        var scope = _scopeAccessor.Current;
        return _database.Locations.SingleOrDefaultAsync(
            location =>
                location.TenantId == scope.TenantId &&
                location.OrganizationId == scope.OrganizationId &&
                location.Id == locationId,
            cancellationToken);
    }

    public async Task SaveOrganizationAsync(
        OrganizationModel organization,
        CancellationToken cancellationToken = default)
    {
        var scope = _scopeAccessor.Current;
        if (organization.TenantId != scope.TenantId || organization.Id != scope.OrganizationId)
            throw new BusinessAccessDeniedException("Organization scope must be assigned by the server.");

        await _database.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveLocationAsync(
        LocationModel location,
        CancellationToken cancellationToken = default)
    {
        var scope = _scopeAccessor.Current;
        if (location.TenantId != scope.TenantId ||
            location.OrganizationId != scope.OrganizationId)
            throw new BusinessAccessDeniedException("Location scope must be assigned by the server.");

        await _database.SaveChangesAsync(cancellationToken);
    }

    public async Task<(OrganizationModel Organization, IReadOnlyList<LocationModel> Locations)?> GetPublicProfileAsync(
        string tenantSlug,
        string organizationSlug,
        CancellationToken cancellationToken = default)
    {
        // Sluggarna kommer ur adressen och är därför en förfrågan, inte ett
        // beslut — samma regel som ResolvePublicLocationAsync följer för
        // salongen. Utan den här kontrollen svarar driftsättningen för vilken
        // klinik som helst i databasen, och den som gissar sluggar kan räkna upp
        // dem. Datan är publicerad, men vem som får servera den är det inte.
        if (!string.Equals(tenantSlug, _deployment.TenantSlug, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(organizationSlug, _deployment.OrganizationSlug, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var organization = await _database.Organizations
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item =>
                    item.Tenant.Slug == tenantSlug &&
                    item.Tenant.IsActive &&
                    item.Slug == organizationSlug &&
                    item.IsActive,
                cancellationToken);
        if (organization is null) return null;

        var locations = await _database.Locations
            .AsNoTracking()
            .Where(location =>
                location.TenantId == organization.TenantId &&
                location.OrganizationId == organization.Id &&
                location.IsActive &&
                location.IsPublic &&
                location.AddressLine1 != null &&
                location.PostalCode != null &&
                location.City != null &&
                location.CountryCode != null)
            .OrderByDescending(location => location.IsDefault)
            .ThenBy(location => location.Name)
            .ToListAsync(cancellationToken);
        return (organization, locations);
    }

    public async Task<IReadOnlyList<OrganizationStaffMemberDTO>> GetStaffAsync(
        CancellationToken cancellationToken = default)
    {
        var scope = _scopeAccessor.Current;
        var rows = await (
                from membership in _database.LocationMemberships.AsNoTracking()
                join location in _database.Locations.AsNoTracking()
                    on new { membership.TenantId, membership.OrganizationId, Id = membership.LocationId }
                    equals new { location.TenantId, location.OrganizationId, location.Id }
                join user in _database.Users.AsNoTracking()
                    on membership.UserId equals user.Id
                where membership.TenantId == scope.TenantId
                    && membership.OrganizationId == scope.OrganizationId
                    && membership.Role == LocationMembershipRole.Employee
                    && user.EmailConfirmed
                    && !user.IsDeleted
                select new
                {
                    membership.UserId,
                    user.FirstName,
                    user.LastName,
                    Email = user.Email ?? string.Empty,
                    membership.IsActive,
                    LocationId = location.Id,
                    LocationName = location.Name,
                    LocationIsActive = location.IsActive,
                })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(row => new { row.UserId, row.FirstName, row.LastName, row.Email })
            .OrderBy(group => group.Key.FirstName)
            .ThenBy(group => group.Key.LastName)
            .Select(group => new OrganizationStaffMemberDTO(
                group.Key.UserId,
                group.Key.FirstName ?? string.Empty,
                group.Key.LastName ?? string.Empty,
                group.Key.Email,
                group
                    .Where(row => row.IsActive && row.LocationIsActive)
                    .OrderBy(row => row.LocationName)
                    .Select(row => new StaffLocationAssignmentDTO(row.LocationId, row.LocationName))
                    .ToList()))
            .ToList();
    }

    public Task<bool> LocationSlugExistsAsync(
        string slug,
        CancellationToken cancellationToken = default)
    {
        var scope = _scopeAccessor.Current;
        return _database.Locations.AsNoTracking().AnyAsync(location =>
            location.TenantId == scope.TenantId &&
            location.OrganizationId == scope.OrganizationId &&
            location.Slug == slug,
            cancellationToken);
    }

    public async Task AddLocationAsync(
        LocationModel location,
        CancellationToken cancellationToken = default)
    {
        var scope = _scopeAccessor.Current;
        if (location.TenantId != scope.TenantId || location.OrganizationId != scope.OrganizationId)
        {
            throw new BusinessAccessDeniedException("Location scope must be assigned by the server.");
        }

        _database.Locations.Add(location);
        await _database.SaveChangesAsync(cancellationToken);
    }

    public async Task<ScopedMembershipMutation> SetEmployeeLocationMembershipAsync(
        Guid locationId,
        string userId,
        bool isActive,
        CancellationToken cancellationToken = default)
    {
        var scope = _scopeAccessor.Current;
        var locationExists = await _database.Locations.AsNoTracking().AnyAsync(location =>
            location.Id == locationId &&
            location.TenantId == scope.TenantId &&
            location.OrganizationId == scope.OrganizationId &&
            location.IsActive,
            cancellationToken);
        if (!locationExists)
        {
            return ScopedMembershipMutation.NotFound;
        }

        var belongsToOrganization = await _database.LocationMemberships.AsNoTracking().AnyAsync(membership =>
            membership.TenantId == scope.TenantId &&
            membership.OrganizationId == scope.OrganizationId &&
            membership.UserId == userId &&
            membership.Role == LocationMembershipRole.Employee,
            cancellationToken);
        if (!belongsToOrganization)
        {
            return ScopedMembershipMutation.NotFound;
        }

        var membership = await _database.LocationMemberships.SingleOrDefaultAsync(candidate =>
            candidate.TenantId == scope.TenantId &&
            candidate.OrganizationId == scope.OrganizationId &&
            candidate.LocationId == locationId &&
            candidate.UserId == userId,
            cancellationToken);

        if (membership == null)
        {
            if (!isActive)
            {
                return ScopedMembershipMutation.NoChange;
            }

            _database.LocationMemberships.Add(new LocationMembershipModel
            {
                Id = Guid.NewGuid(),
                TenantId = scope.TenantId,
                OrganizationId = scope.OrganizationId,
                LocationId = locationId,
                UserId = userId,
                Role = LocationMembershipRole.Employee,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
            });
        }
        else
        {
            if (membership.Role != LocationMembershipRole.Employee)
            {
                return ScopedMembershipMutation.NotFound;
            }

            if (membership.IsActive == isActive)
            {
                return ScopedMembershipMutation.NoChange;
            }

            membership.IsActive = isActive;
        }

        await _database.SaveChangesAsync(cancellationToken);
        return ScopedMembershipMutation.Changed;
    }

    public async Task<LocationReadinessDTO?> GetLocationReadinessAsync(
        Guid locationId,
        CancellationToken cancellationToken = default)
    {
        var scope = _scopeAccessor.Current;
        var location = await _database.Locations.AsNoTracking()
            .Where(candidate =>
                candidate.Id == locationId &&
                candidate.TenantId == scope.TenantId &&
                candidate.OrganizationId == scope.OrganizationId &&
                candidate.IsActive)
            .Select(candidate => new { candidate.Id, candidate.Name, candidate.TimeZoneId })
            .SingleOrDefaultAsync(cancellationToken);
        if (location == null)
        {
            return null;
        }

        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(location.TimeZoneId);
        var localToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, timeZone));

        var assignedEmployeeIds =
            from membership in _database.LocationMemberships.AsNoTracking()
            join user in _database.Users.AsNoTracking()
                on membership.UserId equals user.Id
            where membership.TenantId == scope.TenantId
                && membership.OrganizationId == scope.OrganizationId
                && membership.LocationId == locationId
                && membership.Role == LocationMembershipRole.Employee
                && membership.IsActive
                && user.EmailConfirmed
                && !user.IsDeleted
            select membership.UserId;

        var eligibleEmployeeIds = _database.EmployeeServiceEligibilities.AsNoTracking()
            .Where(eligibility =>
                eligibility.TenantId == scope.TenantId &&
                eligibility.OrganizationId == scope.OrganizationId &&
                eligibility.LocationId == locationId &&
                eligibility.IsActive &&
                assignedEmployeeIds.Contains(eligibility.EmployeeId))
            .Select(eligibility => eligibility.EmployeeId)
            .Distinct();

        var scheduledEmployeeIds = _database.EmployeeWorkDays.AsNoTracking()
            .Where(workDay =>
                workDay.TenantId == scope.TenantId &&
                workDay.OrganizationId == scope.OrganizationId &&
                workDay.LocationId == locationId &&
                workDay.Date >= localToday &&
                assignedEmployeeIds.Contains(workDay.EmployeeId))
            .Select(workDay => workDay.EmployeeId)
            .Distinct();

        var activeServiceCount = await _database.Services.AsNoTracking().CountAsync(service =>
            service.TenantId == scope.TenantId &&
            service.OrganizationId == scope.OrganizationId,
            cancellationToken);
        var assignedCount = await assignedEmployeeIds.Distinct().CountAsync(cancellationToken);
        var eligibleCount = await eligibleEmployeeIds.CountAsync(cancellationToken);
        var scheduledCount = await scheduledEmployeeIds.CountAsync(cancellationToken);
        var bookableCount = await eligibleEmployeeIds
            .Where(employeeId => scheduledEmployeeIds.Contains(employeeId))
            .CountAsync(cancellationToken);

        var missing = new List<string>();
        if (activeServiceCount == 0) missing.Add("active_service");
        if (assignedCount == 0) missing.Add("assigned_employee");
        if (eligibleCount == 0) missing.Add("service_eligibility");
        if (scheduledCount == 0) missing.Add("future_work_day");
        if (assignedCount > 0 && eligibleCount > 0 && scheduledCount > 0 && bookableCount == 0)
        {
            missing.Add("same_employee_bookable");
        }

        return new LocationReadinessDTO(
            location.Id,
            location.Name,
            activeServiceCount,
            assignedCount,
            eligibleCount,
            scheduledCount,
            bookableCount,
            missing.Count == 0,
            missing);
    }

    public async Task<ScopedMembershipMutation> EnsureInvitedStaffMembershipAsync(
        Guid locationId,
        string userId,
        StaffInvitationRole role,
        CancellationToken cancellationToken = default)
    {
        var scope = _scopeAccessor.Current;
        var validTarget = await _database.Locations.AsNoTracking().AnyAsync(location =>
                location.Id == locationId &&
                location.TenantId == scope.TenantId &&
                location.OrganizationId == scope.OrganizationId &&
                location.IsActive,
            cancellationToken);
        var validUser = await _database.Users.AsNoTracking().AnyAsync(user =>
                user.Id == userId && !user.IsDeleted,
            cancellationToken);
        if (!validTarget || !validUser)
        {
            return ScopedMembershipMutation.NotFound;
        }

        // Salongsmedlemskapet gäller alla roller: en administratör som också
        // behandlar kunder måste gå att schemalägga och boka som vem som helst.
        var location = await EnsureLocationMembershipAsync(
            scope, locationId, userId, cancellationToken);
        if (role != StaffInvitationRole.OrganizationAdministrator)
        {
            return location;
        }

        var organization = await EnsureOrganizationAdministratorAsync(
            scope, userId, cancellationToken);
        if (organization == ScopedMembershipMutation.NotFound ||
            location == ScopedMembershipMutation.NotFound)
        {
            return ScopedMembershipMutation.NotFound;
        }

        return organization == ScopedMembershipMutation.Changed
            || location == ScopedMembershipMutation.Changed
                ? ScopedMembershipMutation.Changed
                : ScopedMembershipMutation.NoChange;
    }

    /// <summary>
    /// Klinikadministratören får medlemskap på organisationen, inte på en
    /// salong: behörigheten gäller hela kliniken och ska inte se ut som att hon
    /// arbetar på en viss plats. Salongen i inbjudan används bara för att namnge
    /// kliniken i mejlet.
    /// </summary>
    private async Task<ScopedMembershipMutation> EnsureOrganizationAdministratorAsync(
        ResolvedBusinessScope scope,
        string userId,
        CancellationToken cancellationToken)
    {
        var membership = await _database.OrganizationMemberships.SingleOrDefaultAsync(candidate =>
                candidate.TenantId == scope.TenantId &&
                candidate.OrganizationId == scope.OrganizationId &&
                candidate.UserId == userId,
            cancellationToken);

        if (membership == null)
        {
            _database.OrganizationMemberships.Add(new OrganizationMembershipModel
            {
                Id = Guid.NewGuid(),
                TenantId = scope.TenantId,
                OrganizationId = scope.OrganizationId,
                UserId = userId,
                Role = OrganizationMembershipRole.Administrator,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
            });
        }
        else
        {
            // En inbjudan lägger till behörighet, den ändrar aldrig en roll
            // någon redan har. Annars vore inbjudningsformuläret en väg att
            // nedgradera en kollega utan att det syns som en nedgradering.
            if (membership.Role != OrganizationMembershipRole.Administrator)
            {
                return ScopedMembershipMutation.NotFound;
            }

            if (membership.IsActive)
            {
                return ScopedMembershipMutation.NoChange;
            }

            membership.IsActive = true;
        }

        await _database.SaveChangesAsync(cancellationToken);
        return ScopedMembershipMutation.Changed;
    }

    private async Task<ScopedMembershipMutation> EnsureLocationMembershipAsync(
        ResolvedBusinessScope scope,
        Guid locationId,
        string userId,
        CancellationToken cancellationToken)
    {
        const LocationMembershipRole requested = LocationMembershipRole.Employee;

        var membership = await _database.LocationMemberships.SingleOrDefaultAsync(candidate =>
                candidate.TenantId == scope.TenantId &&
                candidate.OrganizationId == scope.OrganizationId &&
                candidate.LocationId == locationId &&
                candidate.UserId == userId,
            cancellationToken);
        if (membership == null)
        {
            _database.LocationMemberships.Add(new LocationMembershipModel
            {
                Id = Guid.NewGuid(),
                TenantId = scope.TenantId,
                OrganizationId = scope.OrganizationId,
                LocationId = locationId,
                UserId = userId,
                Role = requested,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
            });
        }
        else
        {
            // Samma regel som ovan: en befintlig roll ändras inte av en inbjudan.
            if (membership.Role != requested)
            {
                return ScopedMembershipMutation.NotFound;
            }

            if (membership.IsActive)
            {
                return ScopedMembershipMutation.NoChange;
            }

            membership.IsActive = true;
        }

        await _database.SaveChangesAsync(cancellationToken);
        return ScopedMembershipMutation.Changed;
    }
}
