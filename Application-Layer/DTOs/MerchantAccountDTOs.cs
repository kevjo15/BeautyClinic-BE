namespace Application_Layer.DTOs;

/// <summary>
/// Klinikens betalningsstatus för admin. Innehåller inget som Stripe äger —
/// bankuppgifter och ägaruppgifter finns bara hos Stripe, aldrig hos oss.
/// </summary>
public sealed class MerchantAccountStatusDTO
{
    /// <summary>Falskt innan kliniken påbörjat kopplingen.</summary>
    public bool IsConnected { get; set; }

    /// <summary>Sant först när Stripe säger att kontot får ta betalt.</summary>
    public bool CanAcceptPayments { get; set; }

    /// <summary>Kliniken har lämnat sina uppgifter men Stripe granskar ännu.</summary>
    public bool AwaitingStripeReview { get; set; }

    /// <summary>Utbetalningar till bankkontot är påslagna.</summary>
    public bool PayoutsEnabled { get; set; }

    /// <summary>Satt när betalningar stängts av avsiktligt.</summary>
    public bool IsDisabled { get; set; }

    /// <summary>Klinikens egen Stripe-dashboard, där de ser intäkter och utbetalningar.</summary>
    public string? DashboardUrl { get; set; }
}

/// <summary>Svar när en koppling startas: adressen kliniken ska skickas till.</summary>
public sealed class MerchantOnboardingLinkDTO
{
    public string OnboardingUrl { get; set; } = string.Empty;
}
