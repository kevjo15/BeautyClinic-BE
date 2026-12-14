using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.UserCommands.AcceptStaffInvitation;

public sealed record AcceptStaffInvitationCommand(
    string UserId,
    string Token,
    string Password,
    string ConfirmPassword) : IRequest<OperationResult>;
