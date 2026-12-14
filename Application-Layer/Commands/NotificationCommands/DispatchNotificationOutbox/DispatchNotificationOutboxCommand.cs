using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.NotificationCommands.DispatchNotificationOutbox;

/// <summary>Gör om de utskick som väntar för den aktiva platsen. Returnerar antal skickade.</summary>
public sealed record DispatchNotificationOutboxCommand(int BatchSize = 25)
    : IRequest<OperationResult<int>>;
