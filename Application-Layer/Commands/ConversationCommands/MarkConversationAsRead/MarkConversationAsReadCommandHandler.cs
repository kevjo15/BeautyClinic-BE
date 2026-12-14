using Application_Layer.Interfaces;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.ConversationCommands.MarkConversationAsRead
{
    public class MarkConversationAsReadCommandHandler
        : IRequestHandler<MarkConversationAsReadCommand, OperationResult<List<MarkedMessageResult>>>
    {
        private readonly IConversationRepository _conversationRepository;
        private readonly IConversationAccessService _conversationAccessService;

        public MarkConversationAsReadCommandHandler(
            IConversationRepository conversationRepository,
            IConversationAccessService conversationAccessService)
        {
            _conversationRepository = conversationRepository;
            _conversationAccessService = conversationAccessService;
        }

        public async Task<OperationResult<List<MarkedMessageResult>>> Handle(
            MarkConversationAsReadCommand request,
            CancellationToken cancellationToken)
        {
            var conversation = await _conversationAccessService.GetForUserAsync(
                request.ConversationId,
                request.UserId);

            if (conversation == null)
                return OperationResult<List<MarkedMessageResult>>.Failure("Conversation not found", Domain_Layer.Common.OperationFailureType.NotFound);

            var userId = Guid.Parse(request.UserId);

            var now = DateTime.UtcNow;
            var marked = new List<MarkedMessageResult>();

            foreach (var msg in conversation.Messages)
            {
                if (msg.SenderId != userId && msg.ReadAt == null)
                {
                    msg.ReadAt = now;
                    marked.Add(new MarkedMessageResult { MessageId = msg.Id, ReadAt = now });
                }
            }

            if (marked.Count > 0)
                await _conversationRepository.UpdateAsync(conversation);

            return OperationResult<List<MarkedMessageResult>>.Success(marked);
        }
    }
}
