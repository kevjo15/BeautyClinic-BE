using Application_Layer.DTOs;
using Domain_Layer.Models.SaaS;

namespace Application_Layer.Interfaces;

public enum ScopedMembershipMutation
{
    Changed,
    NoChange,
    NotFound
}

/// <summary>
/// Rollen en inbjudan delar ut. Klienten skickar valet, men servern avgör om
/// den som bjuder in får dela ut den — och en inbjudan ändrar aldrig rollen på
/// någon som redan har en, den lägger bara till.
/// </summary>
public enum StaffInvitationRole
{
    /// <summary>Arbetar på salongen. Kan bokas när behörighet och schema finns.</summary>
    Employee,

    /// <summary>
    /// Administrerar hela kliniken, alla salonger.
    ///
    /// Får medlemskap både på organisationen och på salongen i inbjudan. Det
    /// senare för att en administratör ofta också behandlar kunder — utan
    /// salongsmedlemskapet gick hon inte att schemalägga eller boka.
    /// </summary>
    OrganizationAdministrator
}

public interface IOrganizationAdministrationRepository
{
    Task<IReadOnlyList<ManagedLocationDTO>> GetLocationsAsync(
        CancellationToken cancellationToken = default);

    Task<OrganizationModel?> GetOrganizationAsync(
        CancellationToken cancellationToken = default);

    Task<LocationModel?> GetLocationAsync(
        Guid locationId,
        CancellationToken cancellationToken = default);

    Task SaveOrganizationAsync(
        OrganizationModel organization,
        CancellationToken cancellationToken = default);

    Task SaveLocationAsync(
        LocationModel location,
        CancellationToken cancellationToken = default);

    Task<(OrganizationModel Organization, IReadOnlyList<LocationModel> Locations)?> GetPublicProfileAsync(
        string tenantSlug,
        string organizationSlug,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OrganizationStaffMemberDTO>> GetStaffAsync(
        CancellationToken cancellationToken = default);

    Task<bool> LocationSlugExistsAsync(
        string slug,
        CancellationToken cancellationToken = default);

    Task AddLocationAsync(
        LocationModel location,
        CancellationToken cancellationToken = default);

    Task<ScopedMembershipMutation> SetEmployeeLocationMembershipAsync(
        Guid locationId,
        string userId,
        bool isActive,
        CancellationToken cancellationToken = default);

    Task<LocationReadinessDTO?> GetLocationReadinessAsync(
        Guid locationId,
        CancellationToken cancellationToken = default);

    Task<ScopedMembershipMutation> EnsureInvitedStaffMembershipAsync(
        Guid locationId,
        string userId,
        StaffInvitationRole role,
        CancellationToken cancellationToken = default);

}
