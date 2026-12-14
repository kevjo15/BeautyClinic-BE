using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.AbsenceCommands.RemoveEmployeeAbsence;

public sealed record RemoveEmployeeAbsenceCommand(string EmployeeId, Guid AbsenceId)
    : IRequest<OperationResult>;
