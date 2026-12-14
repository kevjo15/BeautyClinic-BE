using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Queries.MessagesQueries.GetMessagesForConversation
{
    public class GetMessagesForConversationQuery : IRequest<OperationResult<List<MessageDTO>>>
    {
        public Guid ConversationId { get; set; }
        public string UserId { get; set; } = string.Empty;
        public bool CanViewAll { get; set; }
    }
}
