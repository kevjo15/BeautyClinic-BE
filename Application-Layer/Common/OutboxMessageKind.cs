using Domain_Layer.Models;

namespace Application_Layer.Common;

/// <summary>
/// Vilka utskick som får läggas i kön.
///
/// Verifieringskoden saknas medvetet: den gäller i tio minuter, så ett omförsök
/// några minuter senare skulle leverera en kod som redan hunnit förfalla. Ett
/// misslyckat kodutskick löses genom att kunden startar om, inte genom en kö.
/// </summary>
public static class OutboxMessageKind
{
    /// <summary>Bekräftelsen med hanteringslänken efter en gästbokning.</summary>
    public const string GuestBookingConfirmation = "guest.booking_confirmation";

    /// <summary>Hanteringslänken som kunden själv bett om att få igen.</summary>
    public const string GuestManagementLink = "guest.management_link";

    /// <summary>
    /// Notiser till inloggade kunder där tystnad kostar något kunden inte kan
    /// upptäcka själv. Bekräftelse och ändrad bokning saknas medvetet: dem ser
    /// hon i appen nästa gång hon öppnar den.
    /// </summary>
    public const string BookingReminder = "booking.reminder";
    public const string BookingCancellation = "booking.cancellation";
    public const string NoShowFeeCharged = "booking.no_show_fee";

    public static bool IsKnown(string? kind) =>
        kind is GuestBookingConfirmation or GuestManagementLink
             or BookingReminder or BookingCancellation or NoShowFeeCharged;

    public static bool IsGuestLink(string kind) =>
        kind is GuestBookingConfirmation or GuestManagementLink;

    /// <summary>
    /// Notistypen som ska köas, eller null när den inte är värd hållbarhet.
    /// </summary>
    public static string? ForNotificationType(NotificationType type) => type switch
    {
        NotificationType.BookingReminder => BookingReminder,
        NotificationType.BookingCancellation => BookingCancellation,
        NotificationType.NoShowFeeCharged => NoShowFeeCharged,
        _ => null,
    };
}
