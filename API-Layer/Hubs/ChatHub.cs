using System.Security.Claims;
using Application_Layer.Commands.MessageCommands.SendMessage;
using Application_Layer.Commands.NotificationCommands.CreateNotification;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Models;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace API_Layer.Hubs
{
    [Authorize]
    public class ChatHub : Hub
    {
        private readonly IMediator _mediator;
        private readonly IHubContext<NotificationHub, INotificationClient> _notificationHub;
        private readonly IConversationRepository _conversationRepository;
        private readonly IConversationAccessService _conversationAccessService;
        private readonly IBookingRepository _bookingRepository;
        private readonly IBusinessScopeAccessor _scopeAccessor;

        public ChatHub(
            IMediator mediator,
            IHubContext<NotificationHub, INotificationClient> notificationHub,
            IConversationRepository conversationRepository,
            IConversationAccessService conversationAccessService,
            IBookingRepository bookingRepository,
            IBusinessScopeAccessor scopeAccessor)
        {
            _mediator = mediator;
            _notificationHub = notificationHub;
            _conversationRepository = conversationRepository;
            _conversationAccessService = conversationAccessService;
            _bookingRepository = bookingRepository;
            _scopeAccessor = scopeAccessor;
        }

        public async Task SendMessage(string message, Guid conversationId, Guid? bookingId = null)
        {
            var (userId, conversation) = await GetParticipantConversationAsync(conversationId);

            var messageDto = new SendMessageDTO
            {
                Content = message,
                ConversationId = conversationId
            };

            var messageResult = await _mediator.Send(new SendMessageCommand
            {
                MessageDto = messageDto,
                UserId = userId
            });

            if (!messageResult.Successful)
            {
                throw new HubException(messageResult.Error ?? "Message could not be sent");
            }

            var persistedMessage = messageResult.Data!;
            messageDto.Id = persistedMessage.MessageId;
            messageDto.SenderId = persistedMessage.SenderId;
            messageDto.SentAt = persistedMessage.SentAt;

            // A booking ID supplied by a client is navigation metadata, never authority.
            // Keep it only when the booking actually belongs to this conversation.
            Guid? trustedBookingId = null;
            if (bookingId.HasValue)
            {
                var booking = await _bookingRepository.GetByIdAsync(bookingId.Value);
                if (booking?.ConversationId == conversationId)
                {
                    trustedBookingId = booking.Id;
                }
            }

            var senderId = persistedMessage.SenderId;
            var recipientId = conversation.ParticipantIds.FirstOrDefault(id => id != senderId);
            if (recipientId != Guid.Empty)
            {
                var notificationCommand = new CreateNotificationCommand
                {
                    Title = "New Message",
                    Message = message,
                    UserId = recipientId.ToString(),
                    Type = NotificationType.MessageReceived,
                    ConversationId = conversationId,
                    BookingId = trustedBookingId
                };
                var notificationResult = await _mediator.Send(notificationCommand);

                await NotificationHub.SendNotificationToUser(
                    _notificationHub,
                    _scopeAccessor.Current.TenantId,
                    _scopeAccessor.Current.OrganizationId,
                    recipientId.ToString(),
                    "New Message",
                    message,
                    NotificationType.MessageReceived,
                    conversationId,
                    notificationResult.Data?.Id,
                    trustedBookingId);
            }

            await Clients.Groups(ConversationGroups(conversation)).SendAsync("ReceiveMessage", messageDto);
        }

        public async Task JoinConversation(Guid conversationId)
        {
            var (userId, _) = await GetParticipantConversationAsync(conversationId);

            await Groups.AddToGroupAsync(Context.ConnectionId, BusinessScopeSignalRGroupNames.ConversationParticipant(_scopeAccessor.Current, conversationId, userId));
            await Clients.Caller.SendAsync("JoinedConversation", conversationId);
        }

        public async Task LeaveConversation(Guid conversationId)
        {
            var (userId, _) = await GetParticipantConversationAsync(conversationId);

            await Groups.RemoveFromGroupAsync(Context.ConnectionId, BusinessScopeSignalRGroupNames.ConversationParticipant(_scopeAccessor.Current, conversationId, userId));
            await Clients.Caller.SendAsync("LeftConversation", conversationId);
        }

        public async Task StartTyping(Guid conversationId)
        {
            var (userId, conversation) = await GetParticipantConversationAsync(conversationId);

            await Task.WhenAll(ConversationGroups(conversation).Select(group => Clients.OthersInGroup(group).SendAsync("UserTyping", new
            {
                UserId = userId,
                ConversationId = conversationId,
                IsTyping = true
            })));
        }

        public async Task StopTyping(Guid conversationId)
        {
            var (userId, conversation) = await GetParticipantConversationAsync(conversationId);

            await Task.WhenAll(ConversationGroups(conversation).Select(group => Clients.OthersInGroup(group).SendAsync("UserTyping", new
            {
                UserId = userId,
                ConversationId = conversationId,
                IsTyping = false
            })));
        }

        public async Task MarkMessageAsRead(Guid messageId, Guid conversationId)
        {
            var (userId, conversation) = await GetParticipantConversationAsync(conversationId);

            var message = conversation.Messages.FirstOrDefault(m => m.Id == messageId);
            if (message != null && message.ReadAt == null)
            {
                message.ReadAt = DateTime.UtcNow;
                await _conversationRepository.UpdateAsync(conversation);

                await Clients.Groups(ConversationGroups(conversation)).SendAsync("MessageRead", new
                {
                    MessageId = messageId,
                    ReadAt = message.ReadAt,
                    ReadBy = userId
                });
            }
        }

        private async Task<(string UserId, ConversationModel Conversation)> GetParticipantConversationAsync(
            Guid conversationId)
        {
            var userId = Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrWhiteSpace(userId))
            {
                throw new HubException("User not authenticated");
            }

            var conversation = await _conversationAccessService.GetForUserAsync(conversationId, userId);
            if (conversation == null)
            {
                // Do not reveal whether a conversation exists to a non-participant.
                throw new HubException("Conversation not found");
            }

            return (userId, conversation);
        }

        private IReadOnlyList<string> ConversationGroups(ConversationModel conversation) =>
            conversation.ParticipantIds.Distinct().Select(id =>
                BusinessScopeSignalRGroupNames.ConversationParticipant(_scopeAccessor.Current, conversation.Id, id.ToString())).ToArray();
    }
}
