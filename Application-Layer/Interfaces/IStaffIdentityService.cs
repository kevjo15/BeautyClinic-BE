using Domain_Layer.Common;

namespace Application_Layer.Interfaces;

public enum StaffIdentityDelivery
{
    Invitation,
    AccessGranted
}

public sealed record StaffIdentityProvisioning(
    string UserId,
    string Email,
    string? FirstName,
    StaffIdentityDelivery Delivery,
    string? Token);

public interface IStaffIdentityService
{
    /// <summary>
    /// Skapar eller återanvänder inloggningen för en inbjuden person och ger
    /// den Identity-roll som rollen kräver.
    ///
    /// Identity-rollen är en brygga. Behörigheten som gäller är medlemskapet i
    /// kliniken, men 28 endpoints frågar fortfarande efter den gamla globala
    /// rollen — utan den skulle en ny klinikadministratör inte kunna hantera
    /// tjänster eller kategorier. När de endpointsen flyttats till
    /// medlemskapskontroll kan rollen sluta delas ut här.
    /// </summary>
    Task<OperationResult<StaffIdentityProvisioning>> ProvisionStaffAsync(
        string email,
        string firstName,
        string lastName,
        StaffInvitationRole role,
        CancellationToken cancellationToken = default);

    Task<OperationResult> AcceptInvitationAsync(
        string userId,
        string token,
        string password,
        CancellationToken cancellationToken = default);
}
