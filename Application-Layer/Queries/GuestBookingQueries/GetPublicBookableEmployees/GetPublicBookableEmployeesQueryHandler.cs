using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using MediatR;

namespace Application_Layer.Queries.GuestBookingQueries.GetPublicBookableEmployees;

/// <summary>
/// Publik variant av medarbetarlistan. Samma urval som den inloggade — aktiv
/// medarbetare på platsen med eligibility för behandlingen — men bara namnet
/// lämnar servern. Personalens e-postadresser är inte publika uppgifter.
/// </summary>
public sealed class GetPublicBookableEmployeesQueryHandler
    : IRequestHandler<GetPublicBookableEmployeesQuery, List<PublicEmployeeDTO>>
{
    private readonly ILocationStaffRepository _staff;
    private readonly IEmployeeServiceEligibilityRepository _eligibility;
    private readonly IServiceRepository _services;

    public GetPublicBookableEmployeesQueryHandler(
        ILocationStaffRepository staff,
        IEmployeeServiceEligibilityRepository eligibility,
        IServiceRepository services)
    {
        _staff = staff;
        _eligibility = eligibility;
        _services = services;
    }

    public async Task<List<PublicEmployeeDTO>> Handle(
        GetPublicBookableEmployeesQuery request,
        CancellationToken cancellationToken)
    {
        // Okänd behandling ger tom lista, precis som tillgänglighetsfrågan —
        // svaret avslöjar inte om behandlingen finns i en annan organisation.
        if (await _services.GetServiceByIdAsync(request.ServiceId) is null)
        {
            return [];
        }

        var employees = await _staff.GetActiveEmployeesAsync();
        var bookable = new List<PublicEmployeeDTO>();
        foreach (var employee in employees)
        {
            if (await _eligibility.IsEligibleAsync(employee.Id, request.ServiceId))
            {
                bookable.Add(new PublicEmployeeDTO
                {
                    Id = employee.Id,
                    FirstName = employee.FirstName,
                    LastName = employee.LastName
                });
            }
        }

        return bookable;
    }
}
