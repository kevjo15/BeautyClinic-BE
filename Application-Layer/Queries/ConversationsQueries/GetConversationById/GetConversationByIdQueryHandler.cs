using Application_Layer.Queries.ConversationsQueries.GetConversationById;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Queries.ConversationsQueries.GetConversationById
{
    public class GetConversationByIdQueryHandler : IRequestHandler<GetConversationByIdQuery, OperationResult<ConversationDTO>>
    {
        private readonly IConversationAccessService _conversationAccessService;
        private readonly IApplicationMapper _mapper;

        public GetConversationByIdQueryHandler(IConversationAccessService conversationAccessService, IApplicationMapper mapper)
        {
            _conversationAccessService = conversationAccessService;
            _mapper = mapper;
        }

        public async Task<OperationResult<ConversationDTO>> Handle(GetConversationByIdQuery request, CancellationToken cancellationToken)
        {
            var conversation = await _conversationAccessService.GetForUserAsync(
                request.ConversationId,
                request.UserId,
                request.CanViewAll);

            if (conversation == null)
                return OperationResult<ConversationDTO>.Failure(
                    "Conversation not found",
                    OperationFailureType.NotFound);

            return OperationResult<ConversationDTO>.Success(_mapper.ToConversationDto(conversation));
        }
    }
}
