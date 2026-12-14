using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Queries.ReceptionQueries.SearchCustomerRecords;

public sealed class SearchCustomerRecordsQueryHandler
    : IRequestHandler<SearchCustomerRecordsQuery, OperationResult<List<ReceptionCustomerDTO>>>
{
    private const int ResultLimit = 20;
    private readonly IBookingAuthorizationService _authorization;
    private readonly ICustomerRecordRepository _customers;
    private readonly IAuditEventWriter _audit;

    public SearchCustomerRecordsQueryHandler(
        IBookingAuthorizationService authorization,
        ICustomerRecordRepository customers,
        IAuditEventWriter audit)
    {
        _authorization = authorization;
        _customers = customers;
        _audit = audit;
    }

    public async Task<OperationResult<List<ReceptionCustomerDTO>>> Handle(
        SearchCustomerRecordsQuery request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanOperateReception();
        var query = request.Query.Trim();
        if (query.Length < 2 || query.Length > 100)
        {
            return OperationResult<List<ReceptionCustomerDTO>>.Failure(
                "Sök med minst två och högst 100 tecken.",
                OperationFailureType.Validation);
        }

        var customers = await _customers.SearchAsync(query, ResultLimit);
        await _audit.AppendBestEffortAsync(new AuditEventDraft(
            AuditActions.CustomerRecordsSearched,
            AuditTargetTypes.CustomerRecord,
            "search",
            AuditOutcome.Success,
            AuditMetadata.SearchResults(customers.Count),
            IncludeLocation: true), cancellationToken);

        return OperationResult<List<ReceptionCustomerDTO>>.Success(customers
            .Select(customer => new ReceptionCustomerDTO
            {
                Id = customer.Id,
                FirstName = customer.FirstName,
                LastName = customer.LastName,
                Email = customer.Email,
                PhoneNumber = customer.PhoneNumber,
                HasLinkedAccount = customer.LinkedUserId != null
            })
            .ToList());
    }
}
