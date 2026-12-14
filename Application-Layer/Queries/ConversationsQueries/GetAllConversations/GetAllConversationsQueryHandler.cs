using Application_Layer.Queries.ConversationsQueries.GetAllConversations;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using MediatR;

namespace Application_Layer.Queries.ConversationsQueries.GetAllConversations
{
    public class GetAllConversationsQueryHandler : IRequestHandler<GetAllConversationsQuery, List<ConversationDTO>>
    {
        private readonly IConversationAccessService _conversationAccessService;
        private readonly IApplicationMapper _mapper;

        public GetAllConversationsQueryHandler(IConversationAccessService conversationAccessService, IApplicationMapper mapper)
        {
            _conversationAccessService = conversationAccessService;
            _mapper = mapper;
        }

        public async Task<List<ConversationDTO>> Handle(GetAllConversationsQuery request, CancellationToken cancellationToken)
        {
            var conversations = await _conversationAccessService.GetAllForUserAsync(
                request.UserId,
                request.CanViewAll);
            return _mapper.ToConversationDtoList(conversations);
        }
    }
}
