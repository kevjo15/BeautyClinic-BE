using MediatR;

namespace Application_Layer.Queries.EligibilityQueries.GetEmployeeEligibility;

public sealed record GetEmployeeEligibilityQuery(string EmployeeId) : IRequest<List<Guid>>;

public sealed class GetEmployeeEligibilityQueryHandler
    : IRequestHandler<GetEmployeeEligibilityQuery, List<Guid>>
{
    private readonly Application_Layer.Interfaces.IEmployeeServiceEligibilityRepository _eligibilityRepository;
    private readonly Application_Layer.Interfaces.IBookingAuthorizationService _authorization;

    public GetEmployeeEligibilityQueryHandler(
        Application_Layer.Interfaces.IEmployeeServiceEligibilityRepository eligibilityRepository,
        Application_Layer.Interfaces.IBookingAuthorizationService authorization)
    {
        _eligibilityRepository = eligibilityRepository;
        _authorization = authorization;
    }

    public Task<List<Guid>> Handle(GetEmployeeEligibilityQuery request, CancellationToken cancellationToken)
    {
        // Läsning kräver bokningshanterande medlemskap (samma krets som ser
        // personallistan); ingen self-grant-regel för läsning.
        _authorization.EnsureCanManageBookings();
        return _eligibilityRepository.GetEligibleServiceIdsAsync(request.EmployeeId);
    }
}
