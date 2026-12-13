using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.EligibilityCommands.RevokeServiceEligibility;

public sealed record RevokeServiceEligibilityCommand(string EmployeeId, Guid ServiceId)
    : IRequest<OperationResult>;
