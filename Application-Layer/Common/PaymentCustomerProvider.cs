using Application_Layer.Interfaces;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;

namespace Application_Layer.Common;

/// <summary>
/// ADR 0005: kundens Stripe-customer hos den aktuella kliniken. Ersätter det
/// globala <c>ApplicationUser.StripeCustomerId</c> — kortet ligger på klinikens
/// anslutna konto, så samma person har en egen customer per klinik och sparade
/// kort delas medvetet inte mellan kliniker.
/// </summary>
public interface IPaymentCustomerProvider
{
    Task<string> EnsureAsync(string connectedAccountId, UserModel user, CancellationToken cancellationToken);
}

public sealed class PaymentCustomerProvider : IPaymentCustomerProvider
{
    private readonly IPaymentCustomerRepository _paymentCustomers;
    private readonly IStripePaymentService _stripe;

    public PaymentCustomerProvider(
        IPaymentCustomerRepository paymentCustomers,
        IStripePaymentService stripe)
    {
        _paymentCustomers = paymentCustomers;
        _stripe = stripe;
    }

    public async Task<string> EnsureAsync(
        string connectedAccountId,
        UserModel user,
        CancellationToken cancellationToken)
    {
        var existing = await _paymentCustomers.GetForUserAsync(user.Id);
        if (existing is not null)
        {
            return existing.StripeCustomerId;
        }

        var fullName = $"{user.FirstName} {user.LastName}".Trim();
        var stripeCustomerId = await _stripe.EnsureCustomerAsync(
            connectedAccountId,
            user.Id,
            user.Email,
            string.IsNullOrWhiteSpace(fullName) ? null : fullName,
            existingCustomerId: null,
            cancellationToken);

        await _paymentCustomers.AddAsync(new PaymentCustomerModel
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            StripeCustomerId = stripeCustomerId,
            CreatedAtUtc = DateTime.UtcNow,
        });

        return stripeCustomerId;
    }
}
