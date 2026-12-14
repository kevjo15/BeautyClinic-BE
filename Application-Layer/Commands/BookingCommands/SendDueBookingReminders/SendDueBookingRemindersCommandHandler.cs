using Application_Layer.Commands.NotificationCommands.CreateNotification;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Commands.BookingCommands.SendDueBookingReminders
{
    public class SendDueBookingRemindersCommandHandler
        : IRequestHandler<SendDueBookingRemindersCommand, OperationResult<int>>
    {
        private readonly IBookingRepository _bookingRepository;
        private readonly IMediator _mediator;
        private readonly INotificationService _notificationService;
        private readonly INotificationOutboxRepository _outbox;
        private readonly INotificationRepository _notifications;
        private readonly ILogger<SendDueBookingRemindersCommandHandler> _logger;

        public SendDueBookingRemindersCommandHandler(
            IBookingRepository bookingRepository,
            IMediator mediator,
            INotificationService notificationService,
            INotificationOutboxRepository outbox,
            ILogger<SendDueBookingRemindersCommandHandler> logger, INotificationRepository notifications)
        {
            _bookingRepository = bookingRepository;
            _mediator = mediator;
            _notificationService = notificationService;
            _outbox = outbox;
            _notifications = notifications;
            _logger = logger;
        }

        public async Task<OperationResult<int>> Handle(
            SendDueBookingRemindersCommand request, CancellationToken cancellationToken)
        {
            var now = SwedishTime.Now;
            var dueBookings = await _bookingRepository.GetDueForReminderAsync(
                now, now.AddHours(request.LeadTimeHours));

            var sent = 0;
            foreach (var booking in dueBookings)
            {
                // Påminnelser går via kontots notiskanal. Bokningar som ägs av en
                // organisationsägd kundpost (reception, gäst) har ingen sådan kanal
                // och filtreras redan bort i frågan — detta gör invarianten explicit.
                if (string.IsNullOrWhiteSpace(booking.UserId))
                {
                    continue;
                }

                // Per bokning: ett fel får inte stoppa övriga påminnelser. Vid krasch
                // mellan utskick och markering skickas påminnelsen om vid nästa tick —
                // en dubblett är mindre illa än en missad påminnelse (en instans i drift).
                try
                {
                    var serviceName = booking.Service?.Name ?? "din behandling";
                    var title = "Påminnelse om din bokning";
                    var message = $"Påminnelse: din bokning för {serviceName} " +
                                  $"({booking.StartTime:yyyy-MM-dd HH:mm}) närmar sig. Välkommen!";

                    CriticalNotificationQueue.Stage(_notifications, _outbox, booking, title, message,
                        NotificationType.BookingReminder, DateTime.UtcNow);
                    if (!await _bookingRepository.MarkReminderSentAsync(booking.Id, now, booking.StartTime)) continue;
                    sent++;
                    await _notificationService.SendBookingNotificationAsync(booking.UserId, title, message,
                        NotificationType.BookingReminder, booking.Id, NotificationDeliveryScope.FromBooking(booking));
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "Failed to send booking reminder for booking {BookingId}", booking.Id);
                }
            }

            if (sent > 0)
            {
                _logger.LogInformation("Queued {Count} durable booking reminder(s)", sent);
            }

            return OperationResult<int>.Success(sent);
        }
    }
}
