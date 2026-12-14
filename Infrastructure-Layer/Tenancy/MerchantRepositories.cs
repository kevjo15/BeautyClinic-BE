using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Tenancy;

/// <summary>
/// ADR 0005. Scope stämplas av servern och begränsar varje uppslag — ett
/// anslutet konto kan aldrig nås eller ändras från en annan organisation.
/// </summary>
internal sealed class MerchantAccountRepository : IMerchantAccountRepository
{
    private readonly ElsaBeautyDbContext _context;
    private readonly IBusinessScopeAccessor _scopeAccessor;

    public MerchantAccountRepository(
        ElsaBeautyDbContext context,
        IBusinessScopeAccessor scopeAccessor)
    {
        _context = context;
        _scopeAccessor = scopeAccessor;
    }

    public Task<MerchantAccountModel?> GetForCurrentOrganizationAsync()
    {
        var scope = _scopeAccessor.Current;
        return _context.MerchantAccounts
            .FirstOrDefaultAsync(merchant =>
                merchant.TenantId == scope.TenantId &&
                merchant.OrganizationId == scope.OrganizationId);
    }

    public Task<MerchantAccountModel?> FindByStripeAccountIdAsync(string stripeAccountId)
    {
        var scope = _scopeAccessor.Current;
        return _context.MerchantAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(merchant =>
                merchant.StripeAccountId == stripeAccountId &&
                merchant.TenantId == scope.TenantId &&
                merchant.OrganizationId == scope.OrganizationId);
    }

    public async Task AddAsync(MerchantAccountModel merchantAccount)
    {
        var scope = _scopeAccessor.Current;
        merchantAccount.TenantId = scope.TenantId;
        merchantAccount.OrganizationId = scope.OrganizationId;
        await _context.MerchantAccounts.AddAsync(merchantAccount);
        await _context.SaveChangesAsync();
    }

    public async Task UpdateAsync(MerchantAccountModel merchantAccount)
    {
        _context.MerchantAccounts.Update(merchantAccount);
        await _context.SaveChangesAsync();
    }
}

internal sealed class PaymentCustomerRepository : IPaymentCustomerRepository
{
    private readonly ElsaBeautyDbContext _context;
    private readonly IBusinessScopeAccessor _scopeAccessor;

    public PaymentCustomerRepository(
        ElsaBeautyDbContext context,
        IBusinessScopeAccessor scopeAccessor)
    {
        _context = context;
        _scopeAccessor = scopeAccessor;
    }

    public Task<PaymentCustomerModel?> GetForUserAsync(string userId)
    {
        var scope = _scopeAccessor.Current;
        return _context.PaymentCustomers
            .AsNoTracking()
            .FirstOrDefaultAsync(customer =>
                customer.UserId == userId &&
                customer.TenantId == scope.TenantId &&
                customer.OrganizationId == scope.OrganizationId);
    }

    public async Task AddAsync(PaymentCustomerModel paymentCustomer)
    {
        var scope = _scopeAccessor.Current;
        paymentCustomer.TenantId = scope.TenantId;
        paymentCustomer.OrganizationId = scope.OrganizationId;
        await _context.PaymentCustomers.AddAsync(paymentCustomer);
        await _context.SaveChangesAsync();
    }
}
