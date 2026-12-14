using System.Security.Claims;
using API_Layer.Hubs;
using API_Layer.Notifications;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models;
using FakeItEasy;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Test_Layer.ConversationTests;

[TestFixture]
public class SignalRGroupScopeTests
{
    [Test]
    public void GroupNames_AreDeterministicAndSeparatedByBusinessScope()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var organizationA = Guid.NewGuid();
        var organizationB = Guid.NewGuid();
        var conversationId = Guid.NewGuid();
        var userId = Guid.NewGuid().ToString();

        var conversationA = BusinessScopeSignalRGroupNames.Conversation(
            tenantA, organizationA, conversationId);
        var conversationB = BusinessScopeSignalRGroupNames.Conversation(
            tenantB, organizationB, conversationId);
        var userA = BusinessScopeSignalRGroupNames.User(tenantA, organizationA, userId);
        var userB = BusinessScopeSignalRGroupNames.User(tenantB, organizationB, userId);

        Assert.Multiple(() =>
        {
            Assert.That(conversationA, Is.EqualTo(
                $"tenant:{tenantA:D}:org:{organizationA:D}:conversation:{conversationId:D}"));
            Assert.That(userA, Is.EqualTo(
                $"tenant:{tenantA:D}:org:{organizationA:D}:user:{userId}"));
            Assert.That(conversationB, Is.Not.EqualTo(conversationA));
            Assert.That(userB, Is.Not.EqualTo(userA));
        });
    }

    [Test]
    public void NotificationDeliveryScope_RejectsBookingWithoutOwnership()
    {
        var booking = new BookingModel { Id = Guid.NewGuid() };

        Assert.Throws<BusinessScopeUnavailableException>(() =>
            NotificationDeliveryScope.FromBooking(booking));
    }

    [Test]
    public async Task NotificationHub_DisconnectsFromRetainedGroupWhenRequestScopeIsUnavailable()
    {
        var userId = Guid.NewGuid().ToString();
        var connectionId = Guid.NewGuid().ToString();
        var scope = Scope(userId);
        var scopeAccessor = A.Fake<IBusinessScopeAccessor>();
        var context = A.Fake<HubCallerContext>();
        var groups = A.Fake<IGroupManager>();
        var connectionItems = new Dictionary<object, object?>();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId)],
            "test"));
        A.CallTo(() => scopeAccessor.Current).Returns(scope);
        A.CallTo(() => context.User).Returns(principal);
        A.CallTo(() => context.ConnectionId).Returns(connectionId);
        A.CallTo(() => context.Items).Returns(connectionItems);

        var hub = new NotificationHub(scopeAccessor)
        {
            Context = context,
            Groups = groups,
        };

        await hub.OnConnectedAsync();
        A.CallTo(() => scopeAccessor.Current)
            .Throws(new BusinessScopeUnavailableException("Scope disposed before disconnect."));
        await hub.OnDisconnectedAsync(null);

        var expected = BusinessScopeSignalRGroupNames.User(scope, userId);
        A.CallTo(() => groups.AddToGroupAsync(
                connectionId, expected, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => scopeAccessor.Current).MustHaveHappenedOnceExactly();
        A.CallTo(() => groups.RemoveFromGroupAsync(
                connectionId, expected, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task BookingNotificationPublisher_UsesVerifiedDeliveryScopeGroup()
    {
        var userId = Guid.NewGuid().ToString();
        var deliveryScope = new NotificationDeliveryScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var hubContext = A.Fake<IHubContext<NotificationHub, INotificationClient>>();
        var clients = A.Fake<IHubClients<INotificationClient>>();
        var client = A.Fake<INotificationClient>();
        var expected = BusinessScopeSignalRGroupNames.User(deliveryScope, userId);
        A.CallTo(() => hubContext.Clients).Returns(clients);
        A.CallTo(() => clients.Group(expected)).Returns(client);

        var service = new SignalRNotificationService(
            hubContext,
            A.Fake<IUserRepository>(),
            A.Fake<IEmailSender>(),
            A.Fake<ISmsSender>(),
            new ConfigurationBuilder().Build(),
            NullLogger<SignalRNotificationService>.Instance);

        await service.SendBookingNotificationAsync(
            userId,
            "Title",
            "Message",
            NotificationType.BookingReminder,
            Guid.NewGuid(),
            deliveryScope);

        A.CallTo(() => clients.Group(expected)).MustHaveHappenedOnceExactly();
        A.CallTo(() => client.ReceiveNotification(
                A<Application_Layer.DTOs.NotificationDTO>.That.Matches(notification =>
                    notification.UserId == userId &&
                    notification.Type == NotificationType.BookingReminder)))
            .MustHaveHappenedOnceExactly();
    }

    private static ResolvedBusinessScope Scope(string userId) => new(
        Guid.NewGuid(),
        Guid.NewGuid(),
        Guid.NewGuid(),
        userId,
        null,
        null,
        null);
}
