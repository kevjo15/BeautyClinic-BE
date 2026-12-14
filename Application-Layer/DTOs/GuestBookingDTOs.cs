namespace Application_Layer.DTOs;

/// <summary>
/// Medarbetare som visas för en besökare utan konto. Medvetet smalare än
/// <see cref="EmployeeDTO"/>: namnet syns ändå i bokningsflödet, men
/// personalens e-postadresser är inte publika uppgifter.
/// </summary>
public sealed class PublicEmployeeDTO
{
    public string Id { get; set; } = string.Empty;
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
}

/// <summary>Kontaktuppgifter som besökaren själv anger. Telefon är frivillig.</summary>
public sealed class GuestContactDTO
{
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? PhoneNumber { get; set; }
}

/// <summary>
/// Svaret innehåller aldrig koden och avslöjar inte om adressen redan finns
/// som kund eller konto. Adressen maskas så att kunden ändå ser vart koden gick.
/// </summary>
public sealed class GuestBookingSessionDTO
{
    public Guid SessionId { get; set; }
    public string MaskedEmail { get; set; } = string.Empty;
    public DateTime CodeExpiresAtUtc { get; set; }
    public DateTime SessionExpiresAtUtc { get; set; }
    public int AttemptsRemaining { get; set; }
}

/// <summary>Det verifieringen ger: rätt att slutföra just denna session.</summary>
public sealed class GuestVerificationResultDTO
{
    public Guid SessionId { get; set; }
    public DateTime SessionExpiresAtUtc { get; set; }
}

/// <summary>
/// Publik vy av en bokning. Medvetet smalare än <see cref="BookingDTO"/>:
/// inga interna ID:n, ingen kund-e-post, ingen betalningsreferens.
/// </summary>
public sealed class GuestBookingDTO
{
    public string ServiceName { get; set; } = string.Empty;
    public string? EmployeeName { get; set; }
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public decimal Price { get; set; }
    public string Status { get; set; } = "Active";
    public bool CanCancel { get; set; }
}

/// <summary>
/// ADR 0022: svaret bär medvetet ingen token. Klartexttoken lämnar servern
/// enbart i bekräftelsemejlets länk, så den hamnar aldrig i webbläsarhistorik,
/// telemetri eller supportloggar.
/// </summary>
public sealed class GuestBookingCreatedDTO
{
    public GuestBookingDTO Booking { get; set; } = new();

    /// <summary>Falskt när bekräftelsemejlet inte kunde skickas — bokningen står kvar.</summary>
    public bool ManagementLinkSent { get; set; }
}
