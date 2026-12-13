using Application_Layer.Interfaces;
using Domain_Layer.Common;

namespace Application_Layer.Common;

/// <summary>
/// ADR 0005: hämtar klinikens anslutna Stripe-konto och vägrar när det saknas.
/// Detta är den enda vägen till ett konto-id — utan den skulle en betalning
/// kunna hamna på plattformens konto i stället för klinikens, vilket är exakt
/// det den valda modellen finns för att förhindra.
/// </summary>
public interface IMerchantPaymentContext
{
    /// <summary>Kontot att debitera mot, eller ett fel som beskriver varför det inte går.</summary>
    Task<OperationResult<string>> RequireConnectedAccountAsync();
}

public sealed class MerchantPaymentContext : IMerchantPaymentContext
{
    /// <summary>
    /// Samma text oavsett orsak. Kunden kan inte åtgärda något av det, och
    /// detaljerna hör hemma i klinikens administration, inte i kassan.
    /// </summary>
    public const string UnavailableMessage =
        "Onlinebetalning är inte tillgänglig just nu. Kontakta kliniken.";

    private readonly IMerchantAccountRepository _merchantAccounts;
    private readonly IStripePaymentService _stripe;

    public MerchantPaymentContext(
        IMerchantAccountRepository merchantAccounts,
        IStripePaymentService stripe)
    {
        _merchantAccounts = merchantAccounts;
        _stripe = stripe;
    }

    public async Task<OperationResult<string>> RequireConnectedAccountAsync()
    {
        if (!_stripe.IsConfigured)
        {
            return Unavailable();
        }

        var merchantAccount = await _merchantAccounts.GetForCurrentOrganizationAsync();

        // CanAcceptPayments speglar Stripes egen bedömning. Vi gissar aldrig att
        // ett konto är klart — har Stripe inte sagt charges_enabled är det inte det.
        return merchantAccount is null || !merchantAccount.CanAcceptPayments
            ? Unavailable()
            : OperationResult<string>.Success(merchantAccount.StripeAccountId);
    }

    private static OperationResult<string> Unavailable() =>
        OperationResult<string>.Failure(UnavailableMessage, OperationFailureType.Validation);
}
