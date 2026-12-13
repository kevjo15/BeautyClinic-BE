using Domain_Layer.Models.SaaS;
using Domain_Layer.Models;

namespace Application_Layer.Interfaces;

/// <summary>
/// Kön för utskick som misslyckats. Alla uppslag är scope-bundna: en klinik ska
/// aldrig kunna få en annan kliniks utskick skickade åt sig.
/// </summary>
public interface INotificationOutboxRepository
{
    void StageForBooking(string kind, BookingModel booking, DateTime nowUtc, TimeSpan? firstDelay = null);
    Task MarkReminderGenerationSentAsync(Guid bookingId, DateTime generationUtc, DateTime nowUtc, CancellationToken cancellationToken);
    Task MarkSentForBookingAsync(string kind, BookingModel booking, DateTime nowUtc, CancellationToken cancellationToken);
    /// <summary>
    /// Lägger raden i kön direkt. Anropas från felvägen i ett utskick, där det
    /// inte finns någon annan skrivning att haka på.
    /// </summary>
    /// <param name="firstDelay">
    /// Hur länge snabbvägen får försöka innan kön tar över. Notiser till
    /// inloggade kunder skickas direkt och köas samtidigt; kön ska bara vakna om
    /// direktvägen inte hann kvittera.
    /// </param>
    Task EnqueueAsync(
        string kind,
        Guid bookingId,
        DateTime nowUtc,
        TimeSpan? firstDelay = null,
        CancellationToken cancellationToken = default);

    /// <summary>Rader som är mogna för ett nytt försök, äldst först.</summary>
    Task<List<NotificationOutboxModel>> GetDueAsync(
        DateTime nowUtc,
        int limit,
        CancellationToken cancellationToken = default);

    Task MarkSentAsync(Guid id, DateTime nowUtc, CancellationToken cancellationToken = default);

    /// <summary>
    /// Kvitterar en rad som snabbvägen redan levererat. Utan den skulle kön
    /// skicka om ett meddelande kunden precis fått.
    /// </summary>
    Task MarkSentByBookingAsync(
        string kind,
        Guid bookingId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Räknar upp försöket och skjuter fram nästa. Raden överges när försöken
    /// tagit slut — den ligger kvar som spår av att kunden aldrig fick sitt mejl.
    /// </summary>
    Task MarkAttemptFailedAsync(
        Guid id,
        DateTime nowUtc,
        string? error,
        CancellationToken cancellationToken = default);
}
