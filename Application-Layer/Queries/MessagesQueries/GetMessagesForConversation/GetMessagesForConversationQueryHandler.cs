using Application_Layer.Queries.MessagesQueries.GetMessagesForConversation;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Queries.MessagesQueries.GetMessagesForConversation
{
    public class GetMessagesForConversationQueryHandler : IRequestHandler<GetMessagesForConversationQuery, OperationResult<List<MessageDTO>>>
    {
        private readonly IConversationAccessService _conversationAccessService;
        private readonly IApplicationMapper _mapper;

        public GetMessagesForConversationQueryHandler(IConversationAccessService conversationAccessService, IApplicationMapper mapper)
        {
            _conversationAccessService = conversationAccessService;
            _mapper = mapper;
        }

        public async Task<OperationResult<List<MessageDTO>>> Handle(GetMessagesForConversationQuery request, CancellationToken cancellationToken)
        {
            var conversation = await _conversationAccessService.GetForUserAsync(
                request.ConversationId,
                request.UserId,
                request.CanViewAll);

            if (conversation == null)
            {
                return OperationResult<List<MessageDTO>>.Failure(
                    "Conversation not found",
                    OperationFailureType.NotFound);
            }

            return OperationResult<List<MessageDTO>>.Success(
                _mapper.ToMessageDtoList(conversation.Messages));
        }
    }
}
