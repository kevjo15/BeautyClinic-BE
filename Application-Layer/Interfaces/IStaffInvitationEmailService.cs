namespace Application_Layer.Interfaces;

public interface IStaffInvitationEmailService
{
    Task SendInvitationAsync(
        string email,
        string? firstName,
        string userId,
        string token,
        string locationName,
        CancellationToken cancellationToken);

    Task SendAccessGrantedAsync(
        string email,
        string? firstName,
        string locationName,
        CancellationToken cancellationToken);
}
