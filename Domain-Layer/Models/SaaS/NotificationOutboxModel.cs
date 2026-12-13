namespace Domain_Layer.Models.SaaS;

/// <summary>
/// Ett utskick som ska göras om. Raden skapas först när ett direktutskick
/// misslyckats — den lyckade vägen är oförändrad.
///
/// <para><b>Raden bär varken hemligheter eller personuppgifter.</b> Ett mejl
/// till en gäst innehåller hanteringstoken i klartext, och hela gästflödet vilar
/// på att den aldrig lagras — bara dess hashvärde. Kön sparar därför bara vilken
/// bokning det gäller; mottagare och token tas fram när utskicket verkligen
/// görs. Det är också varför raden inte kan "skicka om exakt samma mejl": den
/// skickar ett nytt, likvärdigt.</para>
/// </summary>
public sealed class NotificationOutboxModel
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid LocationId { get; set; }

    /// <summary>Vilket slags utskick raden gäller. Se <c>OutboxMessageKind</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Bokningen utskicket handlar om. Allt annat härleds ur den.</summary>
    public Guid BookingId { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>Tidigast när nästa försök får göras. Bär väntetiden mellan försök.</summary>
    public DateTime AvailableAtUtc { get; set; }

    public int AttemptCount { get; set; }

    /// <summary>Satt när utskicket lyckats. En satt rad plockas aldrig igen.</summary>
    public DateTime? SentAtUtc { get; set; }

    /// <summary>
    /// Satt när försöken tagit slut. Raden ligger kvar som spår av att en kund
    /// aldrig fick sitt mejl — den informationen behöver kliniken vid support.
    /// </summary>
    public DateTime? AbandonedAtUtc { get; set; }

    /// <summary>
    /// Kort felbeskrivning för drift. Trunkeras hårt: leverantörsfel kan råka
    /// innehålla mottagaradressen, och den hör inte hemma här.
    /// </summary>
    public string? LastError { get; set; }
}
