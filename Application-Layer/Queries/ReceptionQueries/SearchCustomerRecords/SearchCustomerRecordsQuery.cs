using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Queries.ReceptionQueries.SearchCustomerRecords;

public sealed record SearchCustomerRecordsQuery(string Query)
    : IRequest<OperationResult<List<ReceptionCustomerDTO>>>;
