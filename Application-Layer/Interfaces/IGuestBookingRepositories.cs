using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;

namespace Application_Layer.Interfaces;

/// <summary>
/// ADR 0022. Alla uppslag begränsas av den server-resolvade scopen; ett
/// sessions-ID från en annan organisation är oskiljbart från ett okänt ID.
/// </summary>
public interface IGuestBookingSessionRepository
{
    Task AddAsync(GuestBookingSessionModel session);
    Task<GuestBookingSessionModel?> GetByIdAsync(Guid id);
    Task UpdateAsync(GuestBookingSessionModel session);
}

public interface IBookingManagementGrantRepository
{
    /// <summary>Stagar grantet på den delade contexten; anroparen sparar i sin transaktion.</summary>
    void Stage(BookingManagementGrantModel grant);
    void StageForBooking(BookingManagementGrantModel grant, BookingModel booking);

    /// <summary>
    /// Skriver stagade grants direkt. Används av flöden som inte har någon
    /// annan skrivning att haka på — en enda SaveChanges är atomär i sig och
    /// behöver ingen omgivande transaktion.
    /// </summary>
    Task SaveStagedAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Hittar bokningen som en giltig token pekar på. Returnerar null för okänd,
    /// återkallad eller utgången token — samma svar för alla tre.
    /// </summary>
    Task<(BookingManagementGrantModel Grant, BookingModel Booking)?> FindActiveByTokenHashAsync(
        string tokenHash,
        DateTime nowUtc);
}
