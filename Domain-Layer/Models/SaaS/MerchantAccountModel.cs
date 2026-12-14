namespace Domain_Layer.Models.SaaS;

/// <summary>
/// ADR 0005: klinikens egna Stripe-konto (Connect Standard). Kliniken är
/// betalningsmottagare — pengarna, återbetalningarna och tvisterna är deras.
/// Plattformen står utanför penningflödet och lagrar bara kopplingen.
/// </summary>
public sealed class MerchantAccountModel
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrganizationId { get; set; }

    /// <summary>Stripes konto-id (acct_...). Skapas av oss, ägs av kliniken.</summary>
    public string StripeAccountId { get; set; } = string.Empty;

    /// <summary>
    /// Stripes egen bedömning. Vi härleder aldrig detta själva — det speglar
    /// vad Stripe svarar, och bara Stripe avgör om ett konto får ta betalt.
    /// </summary>
    public bool ChargesEnabled { get; set; }
    public bool PayoutsEnabled { get; set; }
    public bool DetailsSubmitted { get; set; }

    /// <summary>Satt när kliniken avsiktligt stängts av från betalningar.</summary>
    public DateTime? DisabledAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>
    /// Enda villkoret för att ta emot pengar. Saknas ett aktivt konto ska
    /// betalning misslyckas synligt — aldrig hamna på plattformens konto.
    /// </summary>
    public bool CanAcceptPayments => ChargesEnabled && DisabledAtUtc is null;
}

/// <summary>
/// ADR 0005: kundens Stripe-customer hos den enskilda kliniken. Samma person
/// får en egen customer per klinik, eftersom kortet ligger på klinikens konto.
/// Sparade kort delas därför medvetet inte mellan kliniker.
/// </summary>
public sealed class PaymentCustomerModel
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrganizationId { get; set; }

    /// <summary>Kontot som äger kortet. Gästbetalning är uppskjuten i ADR 0022.</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>Stripe-customer (cus_...) på klinikens anslutna konto.</summary>
    public string StripeCustomerId { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
}
