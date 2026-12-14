using System.Linq;
using System.Reflection;
using System.Security.Claims;
using API_Layer.Controllers;
using API_Layer.Hubs;
using Application_Layer.Common;
using Application_Layer.Commands.MessageCommands.SendMessage;
using Application_Layer.Commands.NotificationCommands.CreateNotification;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using FakeItEasy;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace Test_Layer.ConversationTests;

[TestFixture]
public class TransportAuthorizationTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid OrganizationId = Guid.NewGuid();
    private static readonly Guid LocationId = Guid.NewGuid();

    /// <summary>
    /// Konversationer skapas av bokningsflödet självt — när en bokning görs och
    /// när en medarbetare tilldelas. Det fanns tidigare en POST-endpoint som lät
    /// en Identity-Admin skapa en konversationsrad med vilket innehåll som helst,
    /// utan någon kontroll av deltagare eller bokning. Ingenting anropade den.
    /// Testet låser fast att den inte kommer tillbaka.
    /// </summary>
    [Test]
    public void ConversationController_RequiresAuthentication_AndExposesNoDirectCreationEndpoint()
    {
        var controllerAuthorize = typeof(ConversationController)
            .GetCustomAttribute<AuthorizeAttribute>();

        // Att skicka ett meddelande är rimligen en POST, på en underväg. Det som
        // inte får finnas är en POST på samlingsroten — den skapar en
        // konversation, och det gör bokningsflödet självt.
        var collectionPostEndpoints = typeof(ConversationController)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Select(method => method.GetCustomAttribute<HttpPostAttribute>())
            .Where(attribute => attribute is not null && string.IsNullOrEmpty(attribute.Template))
            .ToArray();

        Assert.That(controllerAuthorize, Is.Not.Null);
        Assert.That(collectionPostEndpoints, Is.Empty);
    }

    [Test]
    public void NotificationHub_DoesNotExposeClientInvocableNotificationSendMethod()
    {
        var sendMethod = typeof(NotificationHub).GetMethod(
            "SendBookingNotification",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);

        Assert.That(sendMethod, Is.Null);
    }

    [TestCase(nameof(ChatHub.StartTyping))]
    [TestCase(nameof(ChatHub.StopTyping))]
    public async Task TypingMethods_WhenConversationIsNotAccessible_DoNotBroadcast(string methodName)
    {
        var userId = Guid.NewGuid();
        var conversationId = Guid.NewGuid();
        var accessService = A.Fake<IConversationAccessService>();
        var clients = A.Fake<IHubCallerClients>();
        A.CallTo(() => accessService.GetForUserAsync(
                conversationId,
                userId.ToString(),
                false))
            .Returns((ConversationModel?)null);

        var hub = CreateHub(userId, accessService, clients);
        Func<Task> action = methodName == nameof(ChatHub.StartTyping)
            ? () => hub.StartTyping(conversationId)
            : () => hub.StopTyping(conversationId);

        var exception = Assert.ThrowsAsync<HubException>(async () => await action());

        Assert.That(exception!.Message, Is.EqualTo("Conversation not found"));
        A.CallTo(() => clients.OthersInGroup(A<string>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task SendMessage_BroadcastsServerMetadataOnce_AndDropsMismatchedBookingId()
    {
        var userId = Guid.NewGuid();
        var recipientId = Guid.NewGuid();
        var conversationId = Guid.NewGuid();
        var suppliedBookingId = Guid.NewGuid();
        var persistedMessageId = Guid.NewGuid();
        var persistedAt = DateTime.UtcNow;
        var conversation = new ConversationModel
        {
            Id = conversationId,
            ParticipantIds = [userId, recipientId]
        };
        var accessService = A.Fake<IConversationAccessService>();
        var clients = A.Fake<IHubCallerClients>();
        var chatClient = A.Fake<IClientProxy>();
        var mediator = A.Fake<IMediator>();
        var bookingRepository = A.Fake<IBookingRepository>();
        var notificationHub = A.Fake<IHubContext<NotificationHub, INotificationClient>>();
        var notificationClients = A.Fake<IHubClients<INotificationClient>>();
        var notificationClient = A.Fake<INotificationClient>();

        A.CallTo(() => accessService.GetForUserAsync(conversationId, userId.ToString(), false))
            .Returns(conversation);
        A.CallTo(() => bookingRepository.GetByIdAsync(suppliedBookingId))
            .Returns(new BookingModel
            {
                Id = suppliedBookingId,
                ConversationId = Guid.NewGuid()
            });
        A.CallTo(() => mediator.Send(A<SendMessageCommand>._, A<CancellationToken>._))
            .Returns(OperationResult<SendMessageResult>.Success(
                new SendMessageResult(persistedMessageId, userId, persistedAt)));
        A.CallTo(() => mediator.Send(A<CreateNotificationCommand>._, A<CancellationToken>._))
            .Returns(OperationResult<NotificationDTO>.Success(new NotificationDTO
            {
                Id = Guid.NewGuid(),
                UserId = recipientId.ToString()
            }));
        var conversationGroup = BusinessScopeSignalRGroupNames.Conversation(
            TenantId, OrganizationId, conversationId);
        var notificationGroup = BusinessScopeSignalRGroupNames.User(
            TenantId, OrganizationId, recipientId.ToString());
        A.CallTo(() => clients.Groups(A<IReadOnlyList<string>>.That.Matches(groups => groups.Count == 2 &&
            groups.Contains(conversationGroup + ":participant:" + userId.ToString("D")) &&
            groups.Contains(conversationGroup + ":participant:" + recipientId.ToString("D")))))
            .Returns(chatClient);
        A.CallTo(() => notificationHub.Clients).Returns(notificationClients);
        A.CallTo(() => notificationClients.Group(notificationGroup)).Returns(notificationClient);

        var hub = CreateHub(
            userId,
            accessService,
            clients,
            mediator,
            notificationHub,
            bookingRepository);

        await hub.SendMessage("Hej", conversationId, suppliedBookingId);

        A.CallTo(() => chatClient.SendCoreAsync(
                "ReceiveMessage",
                A<object?[]>.That.Matches(args =>
                    IsPersistedMessage(args, persistedMessageId, userId, persistedAt)),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => mediator.Send(
                A<CreateNotificationCommand>.That.Matches(command => command.BookingId == null),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => notificationClient.ReceiveNotification(
                A<NotificationDTO>.That.Matches(notification => notification.BookingId == null)))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task JoinConversation_UsesScopedConversationGroup()
    {
        var userId = Guid.NewGuid();
        var conversationId = Guid.NewGuid();
        var connectionId = Guid.NewGuid().ToString();
        var accessService = A.Fake<IConversationAccessService>();
        var clients = A.Fake<IHubCallerClients>();
        var caller = A.Fake<ISingleClientProxy>();
        A.CallTo(() => clients.Caller).Returns(caller);
        A.CallTo(() => accessService.GetForUserAsync(
                conversationId, userId.ToString(), false))
            .Returns(new ConversationModel
            {
                Id = conversationId,
                ParticipantIds = [userId]
            });

        var hub = CreateHub(userId, accessService, clients);
        A.CallTo(() => hub.Context.ConnectionId).Returns(connectionId);

        await hub.JoinConversation(conversationId);

        var expected = BusinessScopeSignalRGroupNames.Conversation(
            TenantId, OrganizationId, conversationId) + ":participant:" + userId.ToString("D");
        A.CallTo(() => hub.Groups.AddToGroupAsync(
                connectionId, expected, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    private static ChatHub CreateHub(
        Guid userId,
        IConversationAccessService accessService,
        IHubCallerClients clients,
        IMediator? mediator = null,
        IHubContext<NotificationHub, INotificationClient>? notificationHub = null,
        IBookingRepository? bookingRepository = null)
    {
        mediator ??= A.Fake<IMediator>();
        notificationHub ??= A.Fake<IHubContext<NotificationHub, INotificationClient>>();
        var conversationRepository = A.Fake<IConversationRepository>();
        bookingRepository ??= A.Fake<IBookingRepository>();
        var context = A.Fake<HubCallerContext>();
        var scopeAccessor = A.Fake<IBusinessScopeAccessor>();
        A.CallTo(() => scopeAccessor.Current).Returns(new ResolvedBusinessScope(
            TenantId,
            OrganizationId,
            LocationId,
            userId.ToString(),
            null,
            null,
            null));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString())],
            "test"));
        A.CallTo(() => context.User).Returns(principal);

        return new ChatHub(
            mediator,
            notificationHub,
            conversationRepository,
            accessService,
            bookingRepository,
            scopeAccessor)
        {
            Context = context,
            Clients = clients,
            Groups = A.Fake<IGroupManager>()
        };
    }

    private static bool IsPersistedMessage(
        object?[] arguments,
        Guid messageId,
        Guid senderId,
        DateTime sentAt)
    {
        if (arguments.Length != 1 || arguments[0] is not SendMessageDTO message)
        {
            return false;
        }

        return message.Id == messageId &&
               message.SenderId == senderId &&
               message.SentAt == sentAt;
    }
}
