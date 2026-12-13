using Domain_Layer.Models;
using MediatR;
using Application_Layer.Mapping;
using Application_Layer.Interfaces;
using Domain_Layer.Common;

namespace Application_Layer.Commands.MessageCommands.SendMessage
{
    public class SendMessageCommandHandler : IRequestHandler<SendMessageCommand, OperationResult<SendMessageResult>>
    {
        private readonly IConversationRepository _conversationRepository;
        private readonly IConversationAccessService _conversationAccessService;
        private readonly IMessageRepository _messageRepository;
        private readonly IApplicationMapper _mapper;

        public SendMessageCommandHandler(
            IConversationRepository conversationRepository,
            IConversationAccessService conversationAccessService,
            IMessageRepository messageRepository,
            IApplicationMapper mapper)
        {
            _conversationRepository = conversationRepository;
            _conversationAccessService = conversationAccessService;
            _messageRepository = messageRepository;
            _mapper = mapper;
        }

        public async Task<OperationResult<SendMessageResult>> Handle(SendMessageCommand request, CancellationToken cancellationToken)
        {
            var conversation = await _conversationAccessService.GetForUserAsync(
                request.MessageDto.ConversationId,
                request.UserId);

            if (conversation == null)
            {
                return OperationResult<SendMessageResult>.Failure(
                    "Conversation not found",
                    OperationFailureType.NotFound);
            }

            var senderId = Guid.Parse(request.UserId);
            var message = _mapper.ToMessageModel(request.MessageDto);
            message.Id = Guid.NewGuid();
            message.SenderId = senderId;
            message.ConversationId = request.MessageDto.ConversationId;
            message.SentAt = DateTime.UtcNow;

            await _messageRepository.CreateAsync(message);

            conversation.LastMessageAt = message.SentAt;
            await _conversationRepository.UpdateAsync(conversation);

            return OperationResult<SendMessageResult>.Success(
                new SendMessageResult(message.Id, message.SenderId, message.SentAt));
        }
    }
}
