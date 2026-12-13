using Domain_Layer.Common;
using Domain_Layer.Models;
using System;
using System.Threading.Tasks;

namespace Application_Layer.Interfaces
{
    public interface IBookingRepository
    {
        Task<BookingModel?> GetByIdAsync(Guid id);
        Task<BookingModel?> GetByIdForReceptionAsync(Guid id);
        Task<List<BookingModel>> GetByUserIdAsync(string userId);
        Task<List<BookingModel>> GetOwnedAcrossLocationsAsync(string userId);
        Task<BookingModel?> GetOwnedByIdAcrossLocationsAsync(Guid id, string userId);
        Task<BookingModel?> GetByPaymentIntentInOrganizationAsync(string paymentIntentId);
        // Trusted payment recovery only; never substitutes for customer/staff authorization.
        Task<BookingModel?> GetByIdInOrganizationAsync(Guid id);

        /// <summary>
        /// ADR 0022: gästens kommande bokningar, hittade via kundpostens
        /// normaliserade e-post. Används bara för att skicka om hanteringslänken,
        /// så resultatet lämnar aldrig servern — svaret till den som frågar är
        /// detsamma oavsett vad som hittas.
        ///
        /// Endast bokningar utan inloggad ägare tas med: en kund med konto
        /// hanterar sina tider i appen och behöver ingen länk.
        /// </summary>
        Task<List<BookingModel>> GetUpcomingGuestBookingsByNormalizedEmailAsync(
            string normalizedEmail,
            DateTime nowUtc);

        /// <summary>
        /// Hämtar bokningar som överlappar intervallet. Operativa queries får bara
        /// aktiva bokningar; sätt <paramref name="includeCancelled"/> = true för
        /// rapportering, där även avbokade (soft-deletade) rader ska med.
        /// </summary>
        Task<List<BookingModel>> GetByDateRangeAsync(DateTime start, DateTime end, bool includeCancelled = false);

        /// <summary>
        /// Aktiva bokningar som ska påminnas: start i (windowStart, windowEnd]
        /// och ingen påminnelse skickad ännu. Service är inkluderad. Detta är en
        /// körs inom worker-skapad Tenant + Organization + Location scope.
        /// </summary>
        Task<List<BookingModel>> GetDueForReminderAsync(DateTime windowStart, DateTime windowEnd);
        /// <summary>
        /// Begränsad worker-mutation inom aktuell scope: uppdaterar endast
        /// ReminderSentAt för den valda bokningen.
        /// </summary>
        Task<bool> MarkReminderSentAsync(Guid bookingId, DateTime reminderSentAt, DateTime expectedStart);
        Task<List<BookingModel>> GetByEmployeeAndRangeAsync(string employeeId, DateTime from, DateTime to);
        Task AddAsync(BookingModel booking);
        Task<bool> TryAddIfNoConflictAsync(BookingModel booking);
        Task<bool> HasConflictAsync(Guid excludeBookingId, string employeeId, DateTime start, DateTime end);

        /// <summary>
        /// Finns en bokning (oavsett status) som redan använt denna Stripe-betalning?
        /// Skydd mot att samma PaymentIntent återanvänds för flera bokningar.
        /// </summary>
        Task<bool> ExistsByPaymentIntentIdAsync(string paymentIntentId);
        Task<BookingModel?> GetByPaymentIntentIdAsync(string paymentIntentId);
        Task UpdateAsync(BookingModel booking);
        Task<List<BookingModel>> GetAllAsync();
    }
}
