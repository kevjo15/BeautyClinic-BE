using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.AuditCommands.PurgeExpiredAuditEvents;

/// <summary>
/// Tar bort auditrader vars period löpt ut. Returnerar antalet borttagna rader.
/// </summary>
public sealed record PurgeExpiredAuditEventsCommand(int MaxRows = 5000)
    : IRequest<OperationResult<int>>;
