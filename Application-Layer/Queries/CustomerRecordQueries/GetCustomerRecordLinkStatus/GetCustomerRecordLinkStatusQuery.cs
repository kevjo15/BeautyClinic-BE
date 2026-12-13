using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Queries.CustomerRecordQueries.GetCustomerRecordLinkStatus;

/// <summary>
/// Låter kontot se om en koppling är möjlig, utan att avslöja vad kliniken har
/// registrerat. Bedömningen är exakt samma som kopplingen använder.
/// </summary>
public sealed record GetCustomerRecordLinkStatusQuery(string UserId)
    : IRequest<OperationResult<CustomerRecordLinkStatusDTO>>;
