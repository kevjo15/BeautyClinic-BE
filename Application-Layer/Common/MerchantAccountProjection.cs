using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;

namespace Application_Layer.Common;

/// <summary>
/// Översätter kontots tillstånd till något en klinikadministratör kan agera på.
/// Delas av läsningen och de två kommandona så att admin aldrig kan visa en
/// annan bild än den servern faktiskt använder för att släppa på betalningar.
/// </summary>
public static class MerchantAccountProjection
{
    /// <summary>Standard-konton loggar in på sin egen Stripe-dashboard.</summary>
    public const string StripeDashboardUrl = "https://dashboard.stripe.com/";

    public static MerchantAccountStatusDTO ToStatus(MerchantAccountModel? merchantAccount)
    {
        if (merchantAccount is null)
        {
            return new MerchantAccountStatusDTO();
        }

        return new MerchantAccountStatusDTO
        {
            IsConnected = true,
            CanAcceptPayments = merchantAccount.CanAcceptPayments,
            PayoutsEnabled = merchantAccount.PayoutsEnabled,
            IsDisabled = merchantAccount.DisabledAtUtc is not null,

            // Uppgifterna är inlämnade men Stripe har ännu inte släppt på betalning.
            AwaitingStripeReview =
                merchantAccount.DetailsSubmitted && !merchantAccount.ChargesEnabled,

            DashboardUrl = StripeDashboardUrl,
        };
    }

    /// <summary>
    /// Skriver in Stripes verdikt. Returnerar false när ingenting ändrats, så
    /// anroparen slipper spara och auditera en no-op.
    /// </summary>
    public static bool ApplyStatus(MerchantAccountModel merchantAccount, StripeAccountStatus status)
    {
        if (merchantAccount.ChargesEnabled == status.ChargesEnabled &&
            merchantAccount.PayoutsEnabled == status.PayoutsEnabled &&
            merchantAccount.DetailsSubmitted == status.DetailsSubmitted)
        {
            return false;
        }

        merchantAccount.ChargesEnabled = status.ChargesEnabled;
        merchantAccount.PayoutsEnabled = status.PayoutsEnabled;
        merchantAccount.DetailsSubmitted = status.DetailsSubmitted;
        merchantAccount.UpdatedAtUtc = DateTime.UtcNow;
        return true;
    }
}
