using Domain_Layer.Models.SaaS;

namespace Application_Layer.Interfaces;

/// <summary>
/// Frånvaro inom det serverresolvade Tenant + Organization + Location-scopet
/// (ADR 0013). Skrivningar tilldelar scope server-side.
/// </summary>
public interface IEmployeeAbsenceRepository
{
    Task<List<EmployeeAbsenceModel>> GetByEmployeeAsync(string employeeId);

    Task<bool> IsAbsentOnAsync(string employeeId, DateOnly date);

    Task<HashSet<DateOnly>> GetAbsentDatesAsync(string employeeId, DateOnly from, DateOnly to);

    /// <summary>
    /// True when an existing absence for the employee overlaps the inclusive interval.
    /// The query is constrained to the server-resolved business scope.
    /// </summary>
    Task<bool> HasOverlapAsync(string employeeId, DateOnly from, DateOnly to);

    Task AddAsync(string employeeId, DateOnly from, DateOnly to);

    /// <summary>Null när ingen rad finns för den anställda med det ID:t.</summary>
    Task<EmployeeAbsenceModel?> FindAsync(string employeeId, Guid absenceId);

    /// <summary>False när ingen rad finns; borttag + SaveChanges i samma anrop.</summary>
    Task<bool> RemoveAsync(string employeeId, Guid absenceId);
}
