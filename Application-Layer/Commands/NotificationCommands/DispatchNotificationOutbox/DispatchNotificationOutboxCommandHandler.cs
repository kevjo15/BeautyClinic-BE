using Microsoft.Extensions.Configuration;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Commands.NotificationCommands.DispatchNotificationOutbox;

/// <summary>
/// Gör om utskick som misslyckats.
///
/// <para>Kön bär varken mottagare eller token — bara vilken bokning det gäller.
/// Allt tas fram här, och en ny hanteringslänk präglas vid utskicket. Det är
/// därför kunden får ett likvärdigt mejl snarare än exakt samma, och det är
/// priset för att aldrig lagra en token i klartext.</para>
/// </summary>
public sealed class DispatchNotificationOutboxCommandHandler
    : IRequestHandler<DispatchNotificationOutboxCommand, OperationResult<int>>
{
    private readonly INotificationOutboxRepository _outbox;
    private readonly IBookingRepository _bookings;
    private readonly ICustomerRecordRepository _customers;
    private readonly IBookingManagementGrantRepository _grants;
    private readonly ILocationStaffRepository _staff;
    private readonly IGuestSecretProtector _secrets;
    private readonly IGuestBookingEmailService _email;
    private readonly INotificationRepository _notifications;
    private readonly IUserRepository _users;
    private readonly IEmailSender _emailSender;
    private readonly ISmsSender _smsSender;
    private readonly IConfiguration _configuration;
    private readonly ILogger<DispatchNotificationOutboxCommandHandler> _logger;

    public DispatchNotificationOutboxCommandHandler(
        INotificationOutboxRepository outbox,
        IBookingRepository bookings,
        ICustomerRecordRepository customers,
        IBookingManagementGrantRepository grants,
        ILocationStaffRepository staff,
        IGuestSecretProtector secrets,
        IGuestBookingEmailService email,
        INotificationRepository notifications,
        IUserRepository users,
        IEmailSender emailSender,
        ISmsSender smsSender,
        ILogger<DispatchNotificationOutboxCommandHandler> logger, IConfiguration configuration)
    {
        _outbox = outbox;
        _bookings = bookings;
        _customers = customers;
        _grants = grants;
        _staff = staff;
        _secrets = secrets;
        _email = email;
        _notifications = notifications;
        _users = users;
        _emailSender = emailSender;
        _smsSender = smsSender;
        _logger = logger;
        _configuration = configuration;
    }

    public async Task<OperationResult<int>> Handle(
        DispatchNotificationOutboxCommand request,
        CancellationToken cancellationToken)
    {
        var nowUtc = DateTime.UtcNow;
        var due = await _outbox.GetDueAsync(nowUtc, request.BatchSize, cancellationToken);
        var sent = 0;

        foreach (var row in due)
        {
            try
            {
                if (await TrySendAsync(row, nowUtc, cancellationToken))
                {
                    await _outbox.MarkSentAsync(row.Id, DateTime.UtcNow, cancellationToken);
                    sent++;
                }
                else
                {
                    // Bokningen finns inte längre, eller saknar en gäst att mejla.
                    // Det blir aldrig bättre av att försöka igen.
                    await _outbox.MarkAttemptFailedAsync(
                        row.Id, DateTime.UtcNow, "no deliverable recipient", cancellationToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning(exception,
                    "Outbox delivery attempt failed for message {MessageId} ({Kind}).",
                    row.Id, row.Kind);

                await _outbox.MarkAttemptFailedAsync(
                    row.Id, DateTime.UtcNow, exception.GetType().Name, cancellationToken);
            }
        }

        return OperationResult<int>.Success(sent);
    }

    private async Task<bool> TrySendAsync(
        NotificationOutboxModel row,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (!OutboxMessageKind.IsKnown(row.Kind))
        {
            return false;
        }

        if (!OutboxMessageKind.IsGuestLink(row.Kind))
        {
            return await TrySendAccountNotificationAsync(row, cancellationToken);
        }

        var booking = await _bookings.GetByIdAsync(row.BookingId);
        if (booking is null || booking.CustomerRecordId is null || booking.UserId is not null)
        {
            return false;
        }

        // En tid som redan varit behöver ingen länk. Att mejla den vore att
        // sprida en token utan att kunden kan göra något med den.
        //
        // SwedishTime.Now, inte DateTime.Now: bokningstider är svensk väggtid
        // med Kind=Unspecified. DateTime.Now är processens lokala tid, som är
        // UTC i App Service — jämförelsen blev då fel med en till två timmar
        // och släppte igenom länkar till tider som redan varit. Lokalt syns
        // det inte, eftersom utvecklingsmaskinen står på Europe/Stockholm.
        if (booking.EndTime <= SwedishTime.Now)
        {
            return false;
        }

        var customer = await _customers.GetByIdAsync(booking.CustomerRecordId.Value);
        if (customer is null || string.IsNullOrWhiteSpace(customer.Email))
        {
            return false;
        }

        var token = _secrets.CreateManagementToken();
        _grants.Stage(new BookingManagementGrantModel
        {
            Id = Guid.NewGuid(),
            BookingId = booking.Id,
            TokenHash = _secrets.Hash(token),
            ExpiresAtUtc = SwedishTime.ToUtc(booking.EndTime)
                .Add(GuestBookingPolicy.ManagementGrantLifetimeAfterVisit),
            CreatedAtUtc = nowUtc,
        });

        // Länken skrivs före utskicket. Ett mejl med en länk som inte hunnit
        // sparas vore värre än inget mejl alls.
        await _grants.SaveStagedAsync(cancellationToken);

        if (row.Kind == OutboxMessageKind.GuestBookingConfirmation)
        {
            await _email.SendBookingConfirmationAsync(
                new GuestBookingConfirmationEmail(
                    customer.Email,
                    customer.FirstName,
                    booking.Service?.Name ?? string.Empty,
                    await ResolveEmployeeNameAsync(booking),
                    booking.StartTime,
                    booking.Service?.Price ?? 0,
                    token),
                cancellationToken);
        }
        else
        {
            await _email.SendManagementLinksAsync(
                new GuestManagementLinksEmail(
                    customer.Email,
                    customer.FirstName,
                    [
                        new GuestManagementLink(
                            booking.Service?.Name ?? string.Empty,
                            booking.StartTime,
                            token),
                    ]),
                cancellationToken);
        }

        return true;
    }

    /// <summary>
    /// Notiser till inloggade kunder. Texten hämtas från den sparade
    /// klocknotisen — kön lagrar aldrig innehåll själv.
    /// </summary>
    private async Task<bool> TrySendAccountNotificationAsync(
        NotificationOutboxModel row,
        CancellationToken cancellationToken)
    {
        var type = row.Kind switch
        {
            OutboxMessageKind.BookingReminder => NotificationType.BookingReminder,
            OutboxMessageKind.BookingCancellation => NotificationType.BookingCancellation,
            _ => NotificationType.NoShowFeeCharged,
        };

        var notification = await _notifications.GetLatestForBookingAsync(row.BookingId, type);
        if (notification is null || string.IsNullOrWhiteSpace(notification.UserId))
        {
            return false;
        }

        // En påminnelse om en tid som redan varit är bara förvirrande. Avbokning
        // och avgift är fortfarande relevanta efteråt.
        if (type == NotificationType.BookingReminder)
        {
            // Staging gives the notification and its outbox row the same UTC
            // generation. An older row must never send a newer reminder.
            if (notification.CreatedAt != row.CreatedAtUtc) return true;
            var booking = await _bookings.GetByIdAsync(row.BookingId);
            // Samma tidszonsskäl som ovan.
            if (booking is null || booking.Status != BookingStatus.Active || booking.ReminderSentAt is null || booking.EndTime <= SwedishTime.Now)
            {
                return false;
            }
        }

        var user = await _users.FindByIdAsync(notification.UserId);
        if (user is null || user.IsDeleted)
        {
            return false;
        }

        var emailEnabled = _configuration.GetValue<bool>("Notifications:EnableEmail");
        var smsEnabled = _configuration.GetValue<bool>("Notifications:EnableSms");
        if (!emailEnabled && !smsEnabled) return true;
        var delivered = false;

        if (emailEnabled && !string.IsNullOrWhiteSpace(user.Email))
        {
            await _emailSender.SendAsync(
                user.Email,
                notification.Title,
                notification.Message,
                System.Net.WebUtility.HtmlEncode(notification.Message),
                cancellationToken);
            delivered = true;
        }

        if (smsEnabled && !string.IsNullOrWhiteSpace(user.PhoneNumber))
        {
            await _smsSender.SendAsync(
                user.PhoneNumber,
                $"{notification.Title}: {notification.Message}",
                cancellationToken);
            delivered = true;
        }

        return delivered;
    }

    private async Task<string?> ResolveEmployeeNameAsync(BookingModel booking)
    {
        var employees = await _staff.GetActiveEmployeesAsync();
        var employee = employees.FirstOrDefault(candidate => candidate.Id == booking.EmployeeId);
        return employee is null
            ? null
            : $"{employee.FirstName} {employee.LastName}".Trim();
    }
}
