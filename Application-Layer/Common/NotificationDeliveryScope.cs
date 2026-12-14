using Domain_Layer.Models;

namespace Application_Layer.Common;

/// <summary>
/// Vilken klinik och plats en notis hör till. Platsen behövs sedan utskicken
/// kan ligga i kö: kön är scope-bunden precis som alla andra repositories, och
/// leveransen sker i en bakgrundstråd som inte har någon request att ärva från.
/// </summary>
public sealed record NotificationDeliveryScope(
    Guid TenantId,
    Guid OrganizationId,
    Guid LocationId)
{
    public static NotificationDeliveryScope FromBooking(BookingModel booking)
    {
        ArgumentNullException.ThrowIfNull(booking);

        // Kolumnerna är obligatoriska sedan ADR 0023, men en bokning som lästs in
        // ofullständigt kan fortfarande bära Guid.Empty. Ett tomt scope får aldrig
        // passera vidare till en notisleverans.
        if (booking.TenantId == Guid.Empty ||
            booking.OrganizationId == Guid.Empty ||
            booking.LocationId == Guid.Empty)
        {
            throw new BusinessScopeUnavailableException(
                $"Booking {booking.Id} has no valid notification delivery scope.");
        }

        return new NotificationDeliveryScope(
            booking.TenantId,
            booking.OrganizationId,
            booking.LocationId);
    }
}
