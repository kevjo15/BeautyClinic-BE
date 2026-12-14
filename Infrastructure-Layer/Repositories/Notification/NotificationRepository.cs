using Application_Layer.Interfaces;
using Domain_Layer.Models;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Repositories.Notification
{
    public class NotificationRepository : INotificationRepository
    {
        private readonly ElsaBeautyDbContext _context;
        private readonly IBusinessScopeAccessor _scopeAccessor;

        public NotificationRepository(
            ElsaBeautyDbContext context,
            IBusinessScopeAccessor scopeAccessor)
        {
            _context = context;
            _scopeAccessor = scopeAccessor;
        }

        public void StageForBooking(NotificationModel notification, BookingModel booking)
        {
            var scope = _scopeAccessor.Current;
            if (booking.TenantId != scope.TenantId || booking.OrganizationId != scope.OrganizationId ||
                booking.LocationId != scope.LocationId || notification.BookingId != booking.Id ||
                notification.UserId != booking.UserId)
                throw new Application_Layer.Common.BusinessAccessDeniedException("Notification booking ownership is inconsistent.");
            notification.TenantId = booking.TenantId;
            notification.OrganizationId = booking.OrganizationId;
            _context.Notifications.Add(notification);
        }

        public async Task<NotificationModel> CreateAsync(NotificationModel notification)
        {
            var sourceScope = await ResolveSourceScopeAsync(notification);
            notification.TenantId = sourceScope.TenantId;
            notification.OrganizationId = sourceScope.OrganizationId;
            notification.CreatedAt = DateTime.UtcNow;
            notification.IsRead = false;

            await _context.Notifications.AddAsync(notification);
            await _context.SaveChangesAsync();

            return notification;
        }

        public async Task<List<NotificationModel>> GetUserNotificationsAsync(string userId, int limit)
        {
            return await ScopedNotifications()
                .Where(n => n.UserId == userId)
                .OrderByDescending(n => n.CreatedAt)
                .Take(limit)
                .Include(n => n.Booking)
                .ToListAsync();
        }

        public Task<NotificationModel?> GetLatestForBookingAsync(
            Guid bookingId,
            NotificationType type)
        {
            return ScopedNotifications()
                .AsNoTracking()
                .Where(item => item.BookingId == bookingId && item.Type == type)
                .OrderByDescending(item => item.CreatedAt)
                .FirstOrDefaultAsync();
        }

        public async Task<NotificationModel?> GetByIdAsync(Guid id)
        {
            return await ScopedNotifications()
                .Include(n => n.Booking)
                .FirstOrDefaultAsync(n => n.Id == id);
        }

        public async Task<NotificationModel> MarkAsReadAsync(Guid id)
        {
            var notification = await ScopedNotifications()
                .FirstOrDefaultAsync(item => item.Id == id);
            if (notification == null)
                throw new KeyNotFoundException($"Notification with ID {id} not found");

            notification.IsRead = true;

            await _context.SaveChangesAsync();
            return notification;
        }

        public async Task<List<NotificationModel>> GetUnreadNotificationsAsync(string userId)
        {
            return await ScopedNotifications()
                .Where(n => n.UserId == userId && !n.IsRead)
                .OrderByDescending(n => n.CreatedAt)
                .Include(n => n.Booking)
                .ToListAsync();
        }

        public async Task DeleteAsync(Guid id)
        {
            var notification = await ScopedNotifications()
                .FirstOrDefaultAsync(item => item.Id == id);
            if (notification == null)
                throw new KeyNotFoundException($"Notification with ID {id} not found");

            _context.Notifications.Remove(notification);
            await _context.SaveChangesAsync();
        }

        private IQueryable<NotificationModel> ScopedNotifications()
        {
            var scope = _scopeAccessor.Current;
            return _context.Notifications.Where(notification =>
                notification.TenantId == scope.TenantId &&
                notification.OrganizationId == scope.OrganizationId);
        }

        private async Task<(Guid TenantId, Guid OrganizationId)> ResolveSourceScopeAsync(
            NotificationModel notification)
        {
            (Guid? TenantId, Guid? OrganizationId)? bookingScope = null;
            if (notification.BookingId.HasValue)
            {
                var bookingSource = await _context.Bookings
                    .Where(booking => booking.Id == notification.BookingId.Value)
                    .Select(booking => new
                    {
                        booking.TenantId,
                        booking.OrganizationId
                    })
                    .SingleOrDefaultAsync();
                if (bookingSource != null)
                {
                    bookingScope = (bookingSource.TenantId, bookingSource.OrganizationId);
                }
            }

            (Guid? TenantId, Guid? OrganizationId)? conversationScope = null;
            if (notification.ConversationId.HasValue)
            {
                var conversationSource = await _context.Conversations
                    .Where(conversation => conversation.Id == notification.ConversationId.Value)
                    .Select(conversation => new
                    {
                        conversation.TenantId,
                        conversation.OrganizationId
                    })
                    .SingleOrDefaultAsync();
                if (conversationSource != null)
                {
                    conversationScope = (
                        conversationSource.TenantId,
                        conversationSource.OrganizationId);
                }
            }

            var source = bookingScope ?? conversationScope;
            if (bookingScope.HasValue && conversationScope.HasValue &&
                bookingScope.Value != conversationScope.Value)
            {
                throw new InvalidOperationException(
                    "Notification booking and conversation must share business scope.");
            }

            if (source is { TenantId: not null, OrganizationId: not null })
            {
                return (source.Value.TenantId.Value, source.Value.OrganizationId.Value);
            }

            var current = _scopeAccessor.Current;
            return (current.TenantId, current.OrganizationId);
        }
    }
}
