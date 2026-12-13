using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.EligibilityCommands.GrantServiceEligibility;

public sealed record GrantServiceEligibilityCommand(string EmployeeId, Guid ServiceId)
    : IRequest<OperationResult>;
