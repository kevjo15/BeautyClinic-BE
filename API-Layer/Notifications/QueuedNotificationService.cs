using System.Threading.Channels;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models;

namespace API_Layer.Notifications;

/// <summary>
/// Keeps slow external delivery outside request-critical booking/payment handlers.
/// The bounded queue prevents unbounded memory growth. A durable outbox is still
/// required before commercial production because an in-memory queue cannot survive
/// a process crash.
/// </summary>
public sealed class QueuedNotificationService : INotificationService
{
    private readonly Channel<BookingNotificationWorkItem> _channel =
        Channel.CreateBounded<BookingNotificationWorkItem>(new BoundedChannelOptions(500)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });

    public Task SendBookingNotificationAsync(
        string userId,
        string title,
        string message,
        NotificationType type,
        Guid bookingId,
        NotificationDeliveryScope deliveryScope) =>
        _channel.Writer.WriteAsync(new BookingNotificationWorkItem(
            userId, title, message, type, bookingId, deliveryScope)).AsTask();

    internal IAsyncEnumerable<BookingNotificationWorkItem> ReadAllAsync(
        CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}

internal sealed record BookingNotificationWorkItem(
    string UserId,
    string Title,
    string Message,
    NotificationType Type,
    Guid BookingId,
    NotificationDeliveryScope DeliveryScope);
