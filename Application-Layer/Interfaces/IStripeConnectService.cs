namespace Application_Layer.Interfaces;

/// <summary>
/// ADR 0005: skapar och läser klinikens anslutna Stripe-konto (Connect Standard).
/// Kliniken fyller i organisationsnummer, bankkonto och ägaruppgifter hos Stripe
/// — vi tar aldrig emot de uppgifterna och ansvarar inte för dem.
/// </summary>
public interface IStripeConnectService
{
    bool IsConfigured { get; }

    /// <summary>Skapar ett tomt anslutet konto. Returnerar Stripes konto-id.</summary>
    Task<string> CreateStandardAccountAsync(
        string organizationName,
        string? email,
        string countryCode,
        CancellationToken cancellationToken);

    /// <summary>
    /// Engångslänk till Stripes registrering. Länken är kortlivad med avsikt —
    /// avbryter kliniken får den hämta en ny i stället för att återanvända en gammal.
    /// </summary>
    Task<string> CreateOnboardingLinkAsync(
        string stripeAccountId,
        string returnUrl,
        string refreshUrl,
        CancellationToken cancellationToken);

    /// <summary>
    /// Stripes egen bedömning av kontot. Null när kontot inte kan läsas — då
    /// behåller vi den status vi redan har i stället för att gissa.
    /// </summary>
    Task<StripeAccountStatus?> GetAccountStatusAsync(
        string stripeAccountId,
        CancellationToken cancellationToken);
}

/// <summary>Endast Stripes verdikt. <c>ChargesEnabled</c> är det som släpper på betalning.</summary>
public sealed record StripeAccountStatus(
    bool ChargesEnabled,
    bool PayoutsEnabled,
    bool DetailsSubmitted);
