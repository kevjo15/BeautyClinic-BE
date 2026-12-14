using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.MessageCommands.SendMessage
{
    public class SendMessageCommand : IRequest<OperationResult<SendMessageResult>>
    {
        public SendMessageDTO MessageDto { get; set; } = new();
        public string UserId { get; set; } = string.Empty;
    }

    public sealed record SendMessageResult(Guid MessageId, Guid SenderId, DateTime SentAt);
}
