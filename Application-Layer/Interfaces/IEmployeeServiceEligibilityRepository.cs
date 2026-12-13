namespace Application_Layer.Interfaces;

/// <summary>
/// Eligibility inom det serverresolvade Tenant + Organization + Location-scopet
/// (ADR 0012). Skrivningar tilldelar scope server-side; revoke deaktiverar
/// (behåller historik) och det filtrerade unika indexet tillåter re-grant.
/// </summary>
public interface IEmployeeServiceEligibilityRepository
{
    Task<bool> IsEligibleAsync(string employeeId, Guid serviceId);

    Task<List<Guid>> GetEligibleServiceIdsAsync(string employeeId);

    /// <summary>False när en aktiv rad redan finns (idempotent no-op för anroparen).</summary>
    Task<bool> GrantAsync(string employeeId, Guid serviceId);

    /// <summary>False när ingen aktiv rad finns.</summary>
    Task<bool> RevokeAsync(string employeeId, Guid serviceId);
}
