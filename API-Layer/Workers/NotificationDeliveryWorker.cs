using API_Layer.Notifications;
using Domain_Layer.Models;
using Domain_Layer.Common;
using API_Layer.Tenancy;
using Application_Layer.Common;
using Application_Layer.Interfaces;

namespace API_Layer.Workers;

public sealed class NotificationDeliveryWorker : BackgroundService
{
    private readonly QueuedNotificationService _queue;
    private readonly IBusinessScopeExecutionScopeFactory _executionScopeFactory;
    private readonly ILogger<NotificationDeliveryWorker> _logger;

    public NotificationDeliveryWorker(
        QueuedNotificationService queue,
        IBusinessScopeExecutionScopeFactory executionScopeFactory,
        ILogger<NotificationDeliveryWorker> logger)
    {
        _queue = queue;
        _executionScopeFactory = executionScopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var item in _queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    using var scope = _executionScopeFactory.CreateScope(new BusinessScopeCoordinates(
                        item.DeliveryScope.TenantId, item.DeliveryScope.OrganizationId, item.DeliveryScope.LocationId));
                    DateTime? reminderGeneration = null;
                    if (item.Type == NotificationType.BookingReminder)
                    {
                        var booking = await scope.ServiceProvider.GetRequiredService<IBookingRepository>().GetByIdForReceptionAsync(item.BookingId);
                        var latest = await scope.ServiceProvider.GetRequiredService<INotificationRepository>().GetLatestForBookingAsync(item.BookingId, item.Type);
                        if (booking is null || booking.Status != BookingStatus.Active || booking.ReminderSentAt is null ||
                            booking.EndTime <= SwedishTime.Now || latest?.Message != item.Message) continue;
                        reminderGeneration = latest.CreatedAt;
                    }
                    var delivery = scope.ServiceProvider.GetRequiredService<SignalRNotificationService>();
                    await delivery.SendBookingNotificationAsync(
                        item.UserId,
                        item.Title,
                        item.Message,
                        item.Type,
                        item.BookingId,
                        item.DeliveryScope);

                    // Snabbvägen lyckades. Kvittera den hållbara raden så att kön
                    // inte skickar om något kunden precis fått.
                    await AcknowledgeAsync(item, reminderGeneration, stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "Background notification delivery failed for booking {BookingId}",
                        item.BookingId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown.
        }
    }

    /// <summary>
    /// Kvitterar den hållbara raden för en kritisk notis. Misslyckas kvittensen
    /// gör kön ett extra utskick — en dubblett är bättre än en missad notis, och
    /// det är samma avvägning påminnelserna redan gör.
    /// </summary>
    private async Task AcknowledgeAsync(
        BookingNotificationWorkItem item,
        DateTime? reminderGeneration,
        CancellationToken cancellationToken)
    {
        var kind = OutboxMessageKind.ForNotificationType(item.Type);
        if (kind is null)
        {
            return;
        }

        try
        {
            using var scope = _executionScopeFactory.CreateScope(new BusinessScopeCoordinates(
                item.DeliveryScope.TenantId,
                item.DeliveryScope.OrganizationId,
                item.DeliveryScope.LocationId));

            var outbox = scope.ServiceProvider
                .GetRequiredService<INotificationOutboxRepository>();
            if (item.Type == NotificationType.BookingReminder)
            {
                if (reminderGeneration.HasValue)
                    await outbox.MarkReminderGenerationSentAsync(item.BookingId, reminderGeneration.Value, DateTime.UtcNow, cancellationToken);
            }
            else await outbox.MarkSentByBookingAsync(kind, item.BookingId, DateTime.UtcNow, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception,
                "Could not acknowledge the durable notification for booking {BookingId}.",
                item.BookingId);
        }
    }
}
