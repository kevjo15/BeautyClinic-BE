using Application_Layer.Interfaces;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Infrastructure_Layer.Identity;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Tenancy;

public sealed class LocationStaffRepository : ILocationStaffRepository
{
    private readonly ElsaBeautyDbContext _database;
    private readonly IBusinessScopeAccessor _scopeAccessor;

    public LocationStaffRepository(
        ElsaBeautyDbContext database,
        IBusinessScopeAccessor scopeAccessor)
    {
        _database = database;
        _scopeAccessor = scopeAccessor;
    }

    public Task<bool> IsActiveEmployeeAsync(string userId)
    {
        var scope = _scopeAccessor.Current;
        return (
            from membership in _database.LocationMemberships.AsNoTracking()
            join user in _database.Users.AsNoTracking()
                on membership.UserId equals user.Id
            where
                membership.TenantId == scope.TenantId &&
                membership.OrganizationId == scope.OrganizationId &&
                membership.LocationId == scope.LocationId &&
                membership.UserId == userId &&
                membership.Role == LocationMembershipRole.Employee &&
                membership.IsActive &&
                user.EmailConfirmed &&
                !user.IsDeleted
            select membership).AnyAsync();
    }

    public async Task<List<UserModel>> GetActiveEmployeesAsync()
    {
        var scope = _scopeAccessor.Current;
        return await (
                from membership in _database.LocationMemberships.AsNoTracking()
                join user in _database.Users.AsNoTracking()
                    on membership.UserId equals user.Id
                where membership.TenantId == scope.TenantId
                    && membership.OrganizationId == scope.OrganizationId
                    && membership.LocationId == scope.LocationId
                    && membership.Role == LocationMembershipRole.Employee
                    && membership.IsActive
                    && user.EmailConfirmed
                    && !user.IsDeleted
                orderby user.FirstName, user.LastName
                select MapToDomainUser(user))
            .ToListAsync();
    }

    private static UserModel MapToDomainUser(ApplicationUser user)
    {
        return new UserModel
        {
            Id = user.Id,
            UserName = user.UserName,
            Email = user.Email,
            PhoneNumber = user.PhoneNumber,
            FirstName = user.FirstName,
            LastName = user.LastName,
            IsDeleted = user.IsDeleted,
            AvatarUrl = user.AvatarUrl,
            EmailConfirmed = user.EmailConfirmed
        };
    }
}
