using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Tenancy;

internal sealed class CustomerRecordRepository : ICustomerRecordRepository
{
    private readonly ElsaBeautyDbContext _context;
    private readonly IBusinessScopeAccessor _scopeAccessor;

    public CustomerRecordRepository(
        ElsaBeautyDbContext context,
        IBusinessScopeAccessor scopeAccessor)
    {
        _context = context;
        _scopeAccessor = scopeAccessor;
    }

    public Task<List<CustomerRecordModel>> SearchAsync(string query, int limit)
    {
        var scope = _scopeAccessor.Current;
        var normalizedText = query.Trim().ToUpperInvariant();
        var normalizedPhone = NormalizePhone(query);

        return _context.CustomerRecords
            .AsNoTracking()
            .Where(customer =>
                customer.TenantId == scope.TenantId &&
                customer.OrganizationId == scope.OrganizationId &&
                !customer.IsArchived &&
                (customer.FirstName.Contains(query) ||
                 customer.LastName.Contains(query) ||
                 customer.NormalizedEmail != null && customer.NormalizedEmail.Contains(normalizedText) ||
                 normalizedPhone != null &&
                    customer.NormalizedPhoneNumber != null &&
                    customer.NormalizedPhoneNumber.Contains(normalizedPhone)))
            .OrderBy(customer => customer.LastName)
            .ThenBy(customer => customer.FirstName)
            .Take(limit)
            .ToListAsync();
    }

    public Task<CustomerRecordModel?> GetByIdAsync(Guid id)
    {
        var scope = _scopeAccessor.Current;
        return _context.CustomerRecords
            .FirstOrDefaultAsync(customer =>
                customer.Id == id &&
                customer.TenantId == scope.TenantId &&
                customer.OrganizationId == scope.OrganizationId &&
                !customer.IsArchived);
    }

    public Task<List<CustomerRecordModel>> FindActiveByNormalizedEmailAsync(
        string normalizedEmail,
        int limit)
    {
        var scope = _scopeAccessor.Current;
        return _context.CustomerRecords
            .Where(customer =>
                customer.TenantId == scope.TenantId &&
                customer.OrganizationId == scope.OrganizationId &&
                !customer.IsArchived &&
                customer.NormalizedEmail == normalizedEmail)
            .OrderBy(customer => customer.CreatedAtUtc)
            .Take(limit)
            .ToListAsync();
    }

    public async Task AddAsync(CustomerRecordModel customer)
    {
        Stage(customer);
        await _context.SaveChangesAsync();
    }

    public void Stage(CustomerRecordModel customer)
    {
        var scope = _scopeAccessor.Current;
        customer.TenantId = scope.TenantId;
        customer.OrganizationId = scope.OrganizationId;
        _context.CustomerRecords.Add(customer);
    }

    public Task<CustomerRecordModel?> GetLinkedRecordAsync(string userId)
    {
        var scope = _scopeAccessor.Current;
        return _context.CustomerRecords
            .AsNoTracking()
            .FirstOrDefaultAsync(customer =>
                customer.TenantId == scope.TenantId &&
                customer.OrganizationId == scope.OrganizationId &&
                !customer.IsArchived &&
                customer.LinkedUserId == userId);
    }

    public Task<List<CustomerRecordModel>> FindLinkableByNormalizedEmailAsync(
        string normalizedEmail,
        int limit)
    {
        var scope = _scopeAccessor.Current;
        return _context.CustomerRecords
            .AsNoTracking()
            .Where(customer =>
                customer.TenantId == scope.TenantId &&
                customer.OrganizationId == scope.OrganizationId &&
                !customer.IsArchived &&
                customer.LinkedUserId == null &&
                customer.NormalizedEmail == normalizedEmail)
            .OrderBy(customer => customer.CreatedAtUtc)
            .Take(limit)
            .ToListAsync();
    }

    public async Task<bool> TryLinkToUserAsync(Guid customerRecordId, string userId)
    {
        var scope = _scopeAccessor.Current;

        // Spårad uppdatering, inte ExecuteUpdate: en stagad obligatorisk auditrad
        // ska sparas i samma SaveChanges som kopplingen. Posten hämtas om med
        // kravet att den fortfarande är okopplad, så en post som hunnit kopplas
        // inte tas över.
        var customer = await _context.CustomerRecords
            .FirstOrDefaultAsync(candidate =>
                candidate.Id == customerRecordId &&
                candidate.TenantId == scope.TenantId &&
                candidate.OrganizationId == scope.OrganizationId &&
                !candidate.IsArchived &&
                candidate.LinkedUserId == null);
        if (customer is null)
        {
            return false;
        }

        customer.LinkedUserId = userId;
        customer.UpdatedAtUtc = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        return true;
    }

    private static string? NormalizePhone(string value)
    {
        var normalized = new string(value.Where(character =>
            char.IsDigit(character) || character == '+').ToArray());
        return normalized.Length >= 3 ? normalized : null;
    }
}
