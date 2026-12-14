using Application_Layer.DTOs;
using Domain_Layer.Common;
using Domain_Layer.Models;

namespace Application_Layer.Common;

/// <summary>
/// Publik projektion av en bokning. Medvetet smalare än <see cref="BookingDTO"/>:
/// den som håller hanteringslänken ska se sitt besök, inte interna identiteter,
/// kunduppgifter eller betalningsreferenser.
/// </summary>
public static class GuestBookingProjection
{
    public static GuestBookingDTO ToGuestBookingDto(
        BookingModel booking,
        string serviceName,
        decimal price,
        string? employeeName)
    {
        return new GuestBookingDTO
        {
            ServiceName = serviceName,
            EmployeeName = employeeName,
            StartTime = booking.StartTime,
            EndTime = booking.EndTime,
            Price = price,
            Status = booking.Status.ToString(),
            CanCancel = CanCancel(booking)
        };
    }

    /// <summary>
    /// Samma gräns som den inloggade avbokningen: en påbörjad eller avslutad
    /// tid går inte att avboka, och en redan avbokad bokning inte heller.
    /// </summary>
    public static bool CanCancel(BookingModel booking) =>
        booking.Status == BookingStatus.Active && booking.StartTime > SwedishTime.Now;
}
