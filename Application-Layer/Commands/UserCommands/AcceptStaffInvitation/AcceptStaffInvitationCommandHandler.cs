using Application_Layer.Interfaces;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.UserCommands.AcceptStaffInvitation;

public sealed class AcceptStaffInvitationCommandHandler
    : IRequestHandler<AcceptStaffInvitationCommand, OperationResult>
{
    private readonly IStaffIdentityService _identity;
    private readonly IApplicationTransactionManager _transactions;

    public AcceptStaffInvitationCommandHandler(
        IStaffIdentityService identity,
        IApplicationTransactionManager transactions)
    {
        _identity = identity;
        _transactions = transactions;
    }

    public async Task<OperationResult> Handle(
        AcceptStaffInvitationCommand request,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _transactions.BeginAsync(
            ApplicationTransactionIsolation.Serializable, cancellationToken);
        var result = await _identity.AcceptInvitationAsync(
            request.UserId,
            request.Token,
            request.Password,
            cancellationToken);
        if (!result.Successful)
        {
            await transaction.RollbackAsync(cancellationToken);
            return result;
        }

        await transaction.CommitAsync(cancellationToken);
        return OperationResult.Success();
    }
}
