namespace Application_Layer.Common;

/// <summary>
/// ADR 0022, ägargodkända värden 2026-07-25. Ändra dem inte tyst — de är
/// säkerhets- och produktbeslut, inte implementationsdetaljer.
/// </summary>
public static class GuestBookingPolicy
{
    /// <summary>Engångskoden i mejlet är giltig i tio minuter.</summary>
    public static readonly TimeSpan VerificationCodeLifetime = TimeSpan.FromMinutes(10);

    /// <summary>Fem felaktiga koder gör sessionen obrukbar. Ny session krävs.</summary>
    public const int MaxVerificationAttempts = 5;

    /// <summary>Hela gästsessionen förfaller efter tjugo minuter.</summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(20);

    /// <summary>Hanteringslänken gäller till trettio dagar efter besökets slut.</summary>
    public static readonly TimeSpan ManagementGrantLifetimeAfterVisit = TimeSpan.FromDays(30);

    /// <summary>Antal siffror i engångskoden.</summary>
    public const int VerificationCodeDigits = 6;
}
