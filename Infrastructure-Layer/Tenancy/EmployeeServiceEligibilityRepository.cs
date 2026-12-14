using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Tenancy;

public sealed class EmployeeServiceEligibilityRepository : IEmployeeServiceEligibilityRepository
{
    private readonly ElsaBeautyDbContext _context;
    private readonly IBusinessScopeAccessor _scopeAccessor;

    public EmployeeServiceEligibilityRepository(
        ElsaBeautyDbContext context,
        IBusinessScopeAccessor scopeAccessor)
    {
        _context = context;
        _scopeAccessor = scopeAccessor;
    }

    public async Task<bool> IsEligibleAsync(string employeeId, Guid serviceId)
    {
        if (string.IsNullOrWhiteSpace(employeeId) || serviceId == Guid.Empty)
        {
            return false;
        }

        var scope = _scopeAccessor.Current;
        return await ScopedActive(scope)
            .AnyAsync(eligibility =>
                eligibility.EmployeeId == employeeId &&
                eligibility.ServiceId == serviceId);
    }

    public async Task<List<Guid>> GetEligibleServiceIdsAsync(string employeeId)
    {
        var scope = _scopeAccessor.Current;
        return await ScopedActive(scope)
            .Where(eligibility => eligibility.EmployeeId == employeeId)
            .Select(eligibility => eligibility.ServiceId)
            .ToListAsync();
    }

    public async Task<bool> GrantAsync(string employeeId, Guid serviceId)
    {
        var scope = _scopeAccessor.Current;
        var alreadyActive = await ScopedActive(scope)
            .AnyAsync(eligibility =>
                eligibility.EmployeeId == employeeId &&
                eligibility.ServiceId == serviceId);
        if (alreadyActive)
        {
            return false;
        }

        _context.EmployeeServiceEligibilities.Add(new EmployeeServiceEligibilityModel
        {
            Id = Guid.NewGuid(),
            TenantId = scope.TenantId,
            OrganizationId = scope.OrganizationId,
            LocationId = scope.LocationId,
            EmployeeId = employeeId,
            ServiceId = serviceId,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        });
        await _context.SaveChangesAsync();
        return true;
    }

    public async Task<bool> RevokeAsync(string employeeId, Guid serviceId)
    {
        var scope = _scopeAccessor.Current;
        var active = await ScopedActive(scope)
            .FirstOrDefaultAsync(eligibility =>
                eligibility.EmployeeId == employeeId &&
                eligibility.ServiceId == serviceId);
        if (active == null)
        {
            return false;
        }

        active.IsActive = false;
        await _context.SaveChangesAsync();
        return true;
    }

    private IQueryable<EmployeeServiceEligibilityModel> ScopedActive(ResolvedBusinessScope scope) =>
        _context.EmployeeServiceEligibilities.Where(eligibility =>
            eligibility.TenantId == scope.TenantId &&
            eligibility.OrganizationId == scope.OrganizationId &&
            eligibility.LocationId == scope.LocationId &&
            eligibility.IsActive);
}
