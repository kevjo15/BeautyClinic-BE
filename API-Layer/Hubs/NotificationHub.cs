using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using System.Security.Claims;
using Domain_Layer.Models;
using Application_Layer.DTOs;

namespace API_Layer.Hubs
{
    public interface INotificationClient
    {
        Task ReceiveNotification(NotificationDTO notification);
    }

    [Authorize]
    public class NotificationHub : Hub<INotificationClient>
    {
        private static readonly object UserGroupItemKey = new();
        private readonly Application_Layer.Interfaces.IBusinessScopeAccessor _scopeAccessor;

        public NotificationHub(Application_Layer.Interfaces.IBusinessScopeAccessor scopeAccessor)
        {
            _scopeAccessor = scopeAccessor;
        }

        public override async Task OnConnectedAsync()
        {
            var userId = Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!string.IsNullOrEmpty(userId))
            {
                var groupName = BusinessScopeSignalRGroupNames.User(
                    _scopeAccessor.Current,
                    userId);
                await Groups.AddToGroupAsync(
                    Context.ConnectionId,
                    groupName);
                Context.Items[UserGroupItemKey] = groupName;
            }
            await base.OnConnectedAsync();
        }

        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            // The request-scoped business context is not guaranteed to remain available
            // during disconnect. Reuse only the server-derived group retained at connect;
            // never resolve scope again or accept a client-supplied group name here.
            if (Context.Items.TryGetValue(UserGroupItemKey, out var storedGroup) &&
                storedGroup is string groupName)
            {
                await Groups.RemoveFromGroupAsync(
                    Context.ConnectionId,
                    groupName);
            }
            await base.OnDisconnectedAsync(exception);
        }

        internal static async Task SendNotificationToUser(
            IHubContext<NotificationHub, INotificationClient> hubContext,
            Guid tenantId,
            Guid organizationId,
            string userId,
            string title,
            string message,
            NotificationType type,
            Guid? conversationId = null,
            Guid? notificationId = null,
            Guid? bookingId = null)
        {
            var notification = new NotificationDTO
            {
                Id = notificationId ?? Guid.NewGuid(),
                Title = title,
                Message = message,
                Type = type,
                CreatedAt = DateTimeOffset.UtcNow,
                IsRead = false,
                UserId = userId,
                ConversationId = conversationId,
                BookingId = bookingId
            };

            var groupName = BusinessScopeSignalRGroupNames.User(tenantId, organizationId, userId);
            await hubContext.Clients.Group(groupName).ReceiveNotification(notification);
        }
    }
}
