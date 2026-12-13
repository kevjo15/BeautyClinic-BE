using Application_Layer.DTOs;
using MediatR;

namespace Application_Layer.Queries.ConversationsQueries.GetAllConversations
{
    public class GetAllConversationsQuery : IRequest<List<ConversationDTO>>
    {
        public string UserId { get; set; } = string.Empty;
        public bool CanViewAll { get; set; }
    }
}
