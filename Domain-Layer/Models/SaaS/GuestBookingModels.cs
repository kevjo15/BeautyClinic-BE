namespace Domain_Layer.Models.SaaS;

/// <summary>
/// ADR 0022: en pågående gästbokning. Sessionen bär det valda tidsförslaget och
/// den e-post som ska verifieras, men den <em>reserverar aldrig</em> tiden —
/// tillgängligheten kontrolleras om vid slutgiltig bokning. Endast en nyckelad
/// hash av engångskoden lagras; klartextkoden lämnar aldrig e-postutskicket.
/// </summary>
public sealed class GuestBookingSessionModel
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid LocationId { get; set; }

    public Guid ServiceId { get; set; }
    public string EmployeeId { get; set; } = string.Empty;

    /// <summary>Svensk väggtid, samma konvention som <see cref="BookingModel.StartTime"/>.</summary>
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }

    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string NormalizedEmail { get; set; } = string.Empty;
    public string? PhoneNumber { get; set; }

    /// <summary>Telefonnumret är frivilligt och räknas inte som verifierat i denna version.</summary>
    public string? NormalizedPhoneNumber { get; set; }

    public string CodeHash { get; set; } = string.Empty;
    public DateTime CodeExpiresAtUtc { get; set; }
    public int AttemptCount { get; set; }
    public DateTime? VerifiedAtUtc { get; set; }
    public DateTime? ConsumedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }

    /// <summary>Sätts när sessionen förbrukats till en bokning. Gör slutsteget idempotent.</summary>
    public Guid? CreatedBookingId { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>
/// ADR 0022: token-baserad åtkomst till exakt en bokning. Endast hashen lagras,
/// så en läckt databas ger ingen åtkomst. Ett rått boknings-ID är aldrig
/// behörighet — grantet är den enda publika auktoriteten.
/// </summary>
public sealed class BookingManagementGrantModel
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid LocationId { get; set; }
    public Guid BookingId { get; set; }

    public string TokenHash { get; set; } = string.Empty;
    public DateTime ExpiresAtUtc { get; set; }

    /// <summary>
    /// Återkallning honoreras vid varje uppslag men sätts inte av något flöde
    /// ännu: en avbokad bokning ska förbli läsbar via sin länk fram till utgång.
    /// </summary>
    public DateTime? RevokedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
