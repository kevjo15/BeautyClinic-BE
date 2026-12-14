using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.AbsenceCommands.SetEmployeeAbsence;

/// <summary>From/To är inklusiva heldagar, "yyyy-MM-dd" (samma stil som arbetsdagar).</summary>
public sealed record SetEmployeeAbsenceCommand(string EmployeeId, string From, string To)
    : IRequest<OperationResult>;
