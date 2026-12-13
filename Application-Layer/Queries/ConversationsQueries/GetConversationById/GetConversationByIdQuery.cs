using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Queries.ConversationsQueries.GetConversationById
{
    public class GetConversationByIdQuery : IRequest<OperationResult<ConversationDTO>>
    {
        public Guid ConversationId { get; set; }
        public string UserId { get; set; } = string.Empty;
        public bool CanViewAll { get; set; }
    }
}
