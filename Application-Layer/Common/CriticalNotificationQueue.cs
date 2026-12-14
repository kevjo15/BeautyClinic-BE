using Application_Layer.Interfaces;
using Domain_Layer.Models;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Common;

/// <summary>
/// Skriver den hållbara kvittensen för en notis som kunden inte kan upptäcka
/// att hon missat.
///
/// <para><b>Varför före utskicket, inte vid fel:</b> notiser går genom en kö i
/// minnet. Ett fel där kan fångas — men startas processen om innan kanalen
/// tömts försvinner meddelandet utan att någon kod körs. Enda sättet att
/// överleva det är att ha skrivit raden till databasen först.</para>
///
/// <para>Raden får ett försprång: snabbvägen levererar normalt på millisekunder
/// och kvitterar då raden, som därmed aldrig plockas av kön.</para>
/// </summary>
public static class CriticalNotificationQueue
{
    public static void Stage(INotificationRepository notifications, INotificationOutboxRepository outbox,
        BookingModel booking, string title, string message, NotificationType type, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(booking.UserId)) return;
        var kind = OutboxMessageKind.ForNotificationType(type)
            ?? throw new ArgumentException("Only critical notifications may use durable staging.", nameof(type));
        notifications.StageForBooking(new NotificationModel
        {
            Id = Guid.NewGuid(), UserId = booking.UserId, BookingId = booking.Id,
            Title = title, Message = message, Type = type, CreatedAt = nowUtc
        }, booking);
        outbox.StageForBooking(kind, booking, nowUtc, FastPathGracePeriod);
    }

    /// <summary>
    /// Hur länge direktvägen får försöka innan kön tar över. Kort nog att en
    /// kund inte väntar länge, långt nog att en normal leverans hinner kvittera.
    /// </summary>
    public static readonly TimeSpan FastPathGracePeriod = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Köar notisen om dess typ är en av de kritiska. Ett fel här får aldrig
    /// avbryta det som utlöste notisen — bokningen är redan avbokad, avgiften
    /// redan dragen — så det loggas och sväljs.
    /// </summary>
    public static async Task TryEnqueueAsync(
        INotificationOutboxRepository outbox,
        ILogger logger,
        NotificationType type,
        Guid bookingId,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var kind = OutboxMessageKind.ForNotificationType(type);
        if (kind is null)
        {
            return;
        }

        try
        {
            await outbox.EnqueueAsync(
                kind,
                bookingId,
                nowUtc,
                FastPathGracePeriod,
                cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogError(exception,
                "Failed to queue a durable {Kind} notification for booking {BookingId}.",
                kind, bookingId);
        }
    }
}
