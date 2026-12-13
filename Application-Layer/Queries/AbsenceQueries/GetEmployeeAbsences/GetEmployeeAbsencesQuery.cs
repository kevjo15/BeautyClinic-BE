using Application_Layer.Interfaces;
using MediatR;

namespace Application_Layer.Queries.AbsenceQueries.GetEmployeeAbsences;

public sealed record EmployeeAbsenceDTO(Guid Id, string From, string To);

public sealed record GetEmployeeAbsencesQuery(string EmployeeId) : IRequest<List<EmployeeAbsenceDTO>>;

public sealed class GetEmployeeAbsencesQueryHandler
    : IRequestHandler<GetEmployeeAbsencesQuery, List<EmployeeAbsenceDTO>>
{
    private readonly IEmployeeAbsenceRepository _absenceRepository;
    private readonly IBookingAuthorizationService _authorization;

    public GetEmployeeAbsencesQueryHandler(
        IEmployeeAbsenceRepository absenceRepository,
        IBookingAuthorizationService authorization)
    {
        _absenceRepository = absenceRepository;
        _authorization = authorization;
    }

    public async Task<List<EmployeeAbsenceDTO>> Handle(
        GetEmployeeAbsencesQuery request, CancellationToken cancellationToken)
    {
        // Medarbetare ser bara sin egen frånvaro. Manager/receptionist/admin behöver
        // datum för bemanning; kunder ser bara utebliven tillgänglighet.
        _authorization.EnsureCanViewAbsence(request.EmployeeId);
        var absences = await _absenceRepository.GetByEmployeeAsync(request.EmployeeId);
        return absences
            .Select(absence => new EmployeeAbsenceDTO(
                absence.Id,
                absence.FromDate.ToString("yyyy-MM-dd"),
                absence.ToDate.ToString("yyyy-MM-dd")))
            .ToList();
    }
}
