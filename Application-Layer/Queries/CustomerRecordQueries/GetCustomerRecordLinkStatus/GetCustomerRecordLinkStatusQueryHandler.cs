using Application_Layer.Commands.CustomerRecordCommands.LinkCustomerRecord;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Queries.CustomerRecordQueries.GetCustomerRecordLinkStatus;

public sealed class GetCustomerRecordLinkStatusQueryHandler
    : IRequestHandler<GetCustomerRecordLinkStatusQuery, OperationResult<CustomerRecordLinkStatusDTO>>
{
    private readonly ICustomerRecordRepository _customers;
    private readonly IUserRepository _users;

    public GetCustomerRecordLinkStatusQueryHandler(
        ICustomerRecordRepository customers,
        IUserRepository users)
    {
        _customers = customers;
        _users = users;
    }

    public async Task<OperationResult<CustomerRecordLinkStatusDTO>> Handle(
        GetCustomerRecordLinkStatusQuery request,
        CancellationToken cancellationToken)
    {
        var status = await CustomerRecordLinking.ResolveStatusAsync(
            request.UserId, _customers, _users);

        return status is null
            ? OperationResult<CustomerRecordLinkStatusDTO>.Failure(
                "Kontot kunde inte hittas.", OperationFailureType.NotFound)
            : OperationResult<CustomerRecordLinkStatusDTO>.Success(status.Value.Status);
    }
}
