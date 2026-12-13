using Application_Layer.Commands.BookingCommands.SendDueBookingReminders;
using Application_Layer.Commands.NotificationCommands.CreateNotification;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using FakeItEasy;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;

namespace Test_Layer.BookingTests;

[TestFixture]
public class SendDueBookingRemindersCommandHandlerTests
{
    private IBookingRepository _bookingRepository = null!;
    private INotificationRepository _notifications = null!;
    private IMediator _mediator = null!;
    private INotificationService _notificationService = null!;
    private SendDueBookingRemindersCommandHandler _handler = null!;

    [SetUp]
    public void SetUp()
    {
        _bookingRepository = A.Fake<IBookingRepository>();
        _mediator = A.Fake<IMediator>();
        _notifications = A.Fake<INotificationRepository>();
        A.CallTo(() => _bookingRepository.MarkReminderSentAsync(A<Guid>._, A<DateTime>._, A<DateTime>._)).Returns(true);
        _notificationService = A.Fake<INotificationService>();
        _handler = new SendDueBookingRemindersCommandHandler(
            _bookingRepository, _mediator, _notificationService, A.Fake<INotificationOutboxRepository>(),
            NullLogger<SendDueBookingRemindersCommandHandler>.Instance, _notifications);
    }

    private static BookingModel DueBooking(string userId = "user-1") => new()
    {
        Id = Guid.NewGuid(),
        TenantId = Guid.NewGuid(),
        OrganizationId = Guid.NewGuid(),
        LocationId = Guid.NewGuid(),
        UserId = userId,
        ServiceId = Guid.NewGuid(),
        StartTime = SwedishTime.Now.AddHours(20),
        EndTime = SwedishTime.Now.AddHours(20).AddMinutes(30),
        Status = BookingStatus.Active,
        ReminderSentAt = null,
        Service = new ServiceModel { Name = "Botox Panna" },
    };

    [Test]
    public async Task Handle_SendsReminderOncePerDueBooking_AndMarksSent()
    {
        var booking = DueBooking();
        A.CallTo(() => _bookingRepository.GetDueForReminderAsync(A<DateTime>._, A<DateTime>._))
            .Returns([booking]);

        var result = await _handler.Handle(
            new SendDueBookingRemindersCommand(24), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True);
            Assert.That(result.Data, Is.EqualTo(1));
            // The repository claims the durable marker atomically.
        });
        A.CallTo(() => _notifications.StageForBooking(A<NotificationModel>.That.Matches(c =>
            c.Type == NotificationType.BookingReminder && c.UserId == booking.UserId && c.BookingId == booking.Id && c.Message.Contains("Botox Panna")), booking))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _notificationService.SendBookingNotificationAsync(
            booking.UserId!, A<string>._, A<string>._,
            NotificationType.BookingReminder, booking.Id,
            A<NotificationDeliveryScope>.That.Matches(scope =>
                scope.TenantId == booking.TenantId &&
                scope.OrganizationId == booking.OrganizationId)))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _bookingRepository.MarkReminderSentAsync(
            booking.Id, A<DateTime>._, A<DateTime>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Handle_QueriesWindowFromNowToLeadTime()
    {
        DateTime capturedStart = default, capturedEnd = default;
        A.CallTo(() => _bookingRepository.GetDueForReminderAsync(A<DateTime>._, A<DateTime>._))
            .Invokes((DateTime start, DateTime end) => { capturedStart = start; capturedEnd = end; })
            .Returns([]);

        await _handler.Handle(new SendDueBookingRemindersCommand(24), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(capturedEnd - capturedStart, Is.EqualTo(TimeSpan.FromHours(24)));
            Assert.That(capturedStart, Is.EqualTo(SwedishTime.Now).Within(TimeSpan.FromMinutes(1)),
                "fönstret ska utgå från svensk väggtid");
        });
    }

    [Test]
    public async Task Handle_WhenNothingIsDue_SendsNothing()
    {
        A.CallTo(() => _bookingRepository.GetDueForReminderAsync(A<DateTime>._, A<DateTime>._))
            .Returns([]);

        var result = await _handler.Handle(
            new SendDueBookingRemindersCommand(24), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True);
            Assert.That(result.Data, Is.EqualTo(0));
        });
        A.CallTo(() => _notificationService.SendBookingNotificationAsync(
            A<string>._, A<string>._, A<string>._, A<NotificationType>._, A<Guid>._,
            A<NotificationDeliveryScope>._))
            .MustNotHaveHappened();
        A.CallTo(() => _bookingRepository.MarkReminderSentAsync(A<Guid>._, A<DateTime>._, A<DateTime>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenOneBookingFails_OthersAreStillReminded()
    {
        var failing = DueBooking("user-fail");
        var healthy = DueBooking("user-ok");
        A.CallTo(() => _bookingRepository.GetDueForReminderAsync(A<DateTime>._, A<DateTime>._))
            .Returns([failing, healthy]);
        A.CallTo(() => _bookingRepository.MarkReminderSentAsync(failing.Id, A<DateTime>._, A<DateTime>._))
            .Throws(new InvalidOperationException("db down"));

        var result = await _handler.Handle(
            new SendDueBookingRemindersCommand(24), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True);
            Assert.That(result.Data, Is.EqualTo(1), "bara den lyckade räknas");
        });
        A.CallTo(() => _notificationService.SendBookingNotificationAsync(
            healthy.UserId!, A<string>._, A<string>._,
            NotificationType.BookingReminder, healthy.Id, A<NotificationDeliveryScope>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _bookingRepository.MarkReminderSentAsync(healthy.Id, A<DateTime>._, A<DateTime>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Reminder_run_writes_no_mandatory_audit_and_still_sends()
    {
        // ADR 0011: påminnelseutskick är operativa högvolymhändelser — medvetet
        // UTANFÖR auditströmmen (loggning räcker; slutgiltig inkludering är TBD).
        // Strukturellt bevis: handlern har inget IAuditEventWriter-beroende alls,
        // så en påminnelsekörning kan aldrig producera auditrader.
        var constructorParameters = typeof(SendDueBookingRemindersCommandHandler)
            .GetConstructors()
            .Single()
            .GetParameters();

        Assert.That(
            constructorParameters.Select(parameter => parameter.ParameterType),
            Has.None.EqualTo(typeof(IAuditEventWriter)),
            "påminnelsehandlern ska inte vara audit-wirad utan ett uttryckligt TBD-beslut");

        // Och utskicket fungerar som vanligt utan audit.
        var due = DueBooking();
        A.CallTo(() => _bookingRepository.GetDueForReminderAsync(A<DateTime>._, A<DateTime>._))
            .Returns([due]);

        var result = await _handler.Handle(
            new SendDueBookingRemindersCommand(24), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True);
            Assert.That(result.Data, Is.EqualTo(1));
        });
    }
}
