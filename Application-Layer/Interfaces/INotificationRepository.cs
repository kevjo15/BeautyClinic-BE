using Domain_Layer.Models;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Application_Layer.Interfaces
{
    public interface INotificationRepository
    {
        Task<NotificationModel> CreateAsync(NotificationModel notification);
        void StageForBooking(NotificationModel notification, BookingModel booking);
        Task<List<NotificationModel>> GetUserNotificationsAsync(string userId, int limit);
        Task<NotificationModel?> GetByIdAsync(Guid id);

        /// <summary>
        /// Den sparade klocknotisen för en bokning och typ. Kön lagrar ingen
        /// text själv — den hämtar den härifrån när utskicket görs om, så
        /// meddelandet finns på ett ställe i stället för två.
        /// </summary>
        Task<NotificationModel?> GetLatestForBookingAsync(Guid bookingId, NotificationType type);
        Task<NotificationModel> MarkAsReadAsync(Guid id);
        Task<List<NotificationModel>> GetUnreadNotificationsAsync(string userId);
        Task DeleteAsync(Guid id);
    }
}
