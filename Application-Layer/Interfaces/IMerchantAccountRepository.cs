using Domain_Layer.Models.SaaS;

namespace Application_Layer.Interfaces;

/// <summary>
/// ADR 0005. Allt begränsas av den server-resolvade scopen: ett anslutet konto
/// tillhör exakt en organisation och kan inte nås från en annan.
/// </summary>
public interface IMerchantAccountRepository
{
    Task<MerchantAccountModel?> GetForCurrentOrganizationAsync();

    /// <summary>
    /// Uppslag på Stripes konto-id inom aktuell scope. Används för att avgöra om
    /// en inkommande webhook verkligen gäller den här driftsättningens klinik.
    /// </summary>
    Task<MerchantAccountModel?> FindByStripeAccountIdAsync(string stripeAccountId);

    Task AddAsync(MerchantAccountModel merchantAccount);
    Task UpdateAsync(MerchantAccountModel merchantAccount);
}

public interface IPaymentCustomerRepository
{
    Task<PaymentCustomerModel?> GetForUserAsync(string userId);
    Task AddAsync(PaymentCustomerModel paymentCustomer);
}
