using Application_Layer.Commands.ConversationCommands.MarkConversationAsRead;
using Application_Layer.Commands.MessageCommands.SendMessage;
using Application_Layer.DTOs;
using Application_Layer.Queries.ConversationsQueries.GetAllConversations;
using Application_Layer.Queries.ConversationsQueries.GetConversationById;
using Application_Layer.Queries.MessagesQueries.GetMessagesForConversation;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using API_Layer.Hubs;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;
using Microsoft.AspNetCore.SignalR;

namespace API_Layer.Controllers
{
    [ApiController]
    [Authorize]
    [Route("api/conversations")]
    public class ConversationController : BaseApiController
    {
        private readonly IMediator _mediator;
        private readonly IHubContext<ChatHub> _chatHub;
        private readonly IBusinessScopeAccessor _scope;
        private readonly IConversationRepository _conversations;

        public ConversationController(IMediator mediator, IHubContext<ChatHub> chatHub, IBusinessScopeAccessor scope, IConversationRepository conversations)
        {
            _mediator = mediator;
            _chatHub = chatHub;
            _scope = scope;
            _conversations = conversations;
        }

        private bool CanReadAllConversations => User.IsInRole("Admin") &&
            _scope.Current.UserId == CurrentUserId &&
            (_scope.Current.TenantRole is TenantMembershipRole.Owner or TenantMembershipRole.Administrator ||
             _scope.Current.OrganizationRole == OrganizationMembershipRole.Administrator);

        [HttpGet]
        public async Task<IActionResult> GetAllConversations()
        {
            if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

            var query = new GetAllConversationsQuery
            {
                UserId = userId,
                CanViewAll = CanReadAllConversations
            };

            var result = await _mediator.Send(query);
            return Ok(result);
        }

        [HttpGet("{conversationId}")]
        public async Task<IActionResult> GetConversationById(Guid conversationId)
        {
            if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

            var query = new GetConversationByIdQuery
            {
                ConversationId = conversationId,
                UserId = userId,
                CanViewAll = CanReadAllConversations
            };

            var result = await _mediator.Send(query);
            return HandleResult(result, data => Ok(data));
        }

        [HttpGet("{conversationId}/messages")]
        public async Task<IActionResult> GetMessagesForConversation(Guid conversationId)
        {
            if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

            var query = new GetMessagesForConversationQuery
            {
                ConversationId = conversationId,
                UserId = userId,
                CanViewAll = CanReadAllConversations
            };

            var result = await _mediator.Send(query);
            return HandleResult(result, data => Ok(data));
        }

        [HttpPost("{conversationId}/messages")]
        public async Task<IActionResult> SendMessage(Guid conversationId, [FromBody] SendMessageDTO messageDto)
        {
            if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

            var command = new SendMessageCommand
            {
                MessageDto = messageDto,
                UserId = userId
            };

            command.MessageDto.ConversationId = conversationId;
            command.MessageDto.SenderId = Guid.Empty;
            command.MessageDto.SentAt = default;

            var result = await _mediator.Send(command);
            return HandleResult(result, messageResult => Ok(messageResult.MessageId));
        }

        [HttpPatch("{conversationId}/read")]
        public async Task<IActionResult> MarkConversationAsRead(Guid conversationId)
        {
            if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

            var command = new MarkConversationAsReadCommand
            {
                ConversationId = conversationId,
                UserId = userId
            };

            var result = await _mediator.Send(command);
            if (!result.Successful)
                return HandleResult(result);

            var markedMessages = result.Data ?? [];
            if (markedMessages.Count > 0)
            {
                var conversation = await _conversations.GetByIdAsync(conversationId);
                var groups = conversation?.ParticipantIds.Distinct().Select(id =>
                    BusinessScopeSignalRGroupNames.ConversationParticipant(_scope.Current, conversationId, id.ToString())).ToArray() ?? [];
                if (groups.Length > 0) await _chatHub.Clients.Groups(groups).SendAsync("ConversationReadBatch", new
                {
                    MessageIds = markedMessages.Select(msg => msg.MessageId),
                    ReadAt = markedMessages.Max(msg => msg.ReadAt),
                    ReadBy = userId
                });
            }

            return Ok();
        }
    }
}
