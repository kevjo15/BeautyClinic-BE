namespace Application_Layer.Interfaces;

/// <summary>
/// ADR 0022. Utskicken sker efter att databasarbetet lyckats. Ett misslyckat
/// mejl får inte skapa en bokning som kunden inte kan hantera, och inte heller
/// rulla tillbaka en bokning som redan är bekräftad — se anropsplatserna.
/// </summary>
public interface IGuestBookingEmailService
{
    Task SendVerificationCodeAsync(
        string email,
        string firstName,
        string code,
        TimeSpan validFor,
        CancellationToken cancellationToken);

    Task SendBookingConfirmationAsync(
        GuestBookingConfirmationEmail confirmation,
        CancellationToken cancellationToken);

    /// <summary>
    /// Skickar om hanteringslänkarna för en gästs kommande bokningar.
    ///
    /// Behövs eftersom token bara finns i det ursprungliga mejlet: går det
    /// förlorat — leverantörsavbrott, skräppost, raderat av misstag — har gästen
    /// annars ingen väg tillbaka till sin egen bokning.
    /// </summary>
    Task SendManagementLinksAsync(
        GuestManagementLinksEmail links,
        CancellationToken cancellationToken);
}

/// <summary>Endast värden kunden själv angett eller redan ser i flödet.</summary>
public sealed record GuestBookingConfirmationEmail(
    string Email,
    string FirstName,
    string ServiceName,
    string? EmployeeName,
    DateTime StartTime,
    decimal Price,
    string ManagementToken);

/// <summary>
/// En gäst kan ha flera kommande tider. Alla samlas i ett mejl så att en begäran
/// ger ett utskick, oavsett hur många bokningar adressen har.
/// </summary>
public sealed record GuestManagementLinksEmail(
    string Email,
    string FirstName,
    IReadOnlyList<GuestManagementLink> Links);

public sealed record GuestManagementLink(
    string ServiceName,
    DateTime StartTime,
    string ManagementToken);
