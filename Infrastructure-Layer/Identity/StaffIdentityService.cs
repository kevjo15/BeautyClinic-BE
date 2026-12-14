using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Microsoft.AspNetCore.Identity;

namespace Infrastructure_Layer.Identity;

public sealed class StaffIdentityService : IStaffIdentityService
{
    public const string InvitationPurpose = "elsa-staff-invitation-v1";
    private const string InvalidInvitationMessage =
        "Inbjudningslänken är ogiltig, har gått ut eller har redan använts. Kontakta salongens administratör.";

    private readonly UserManager<ApplicationUser> _userManager;

    public StaffIdentityService(UserManager<ApplicationUser> userManager)
    {
        _userManager = userManager;
    }

    public async Task<OperationResult<StaffIdentityProvisioning>> ProvisionStaffAsync(
        string email,
        string firstName,
        string lastName,
        StaffInvitationRole role,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalizedEmail = email.Trim();
        var user = await _userManager.FindByEmailAsync(normalizedEmail);
        if (user?.IsDeleted == true)
        {
            return OperationResult<StaffIdentityProvisioning>.Failure(
                "Kontot kan inte bjudas in.", OperationFailureType.Conflict);
        }

        if (user == null)
        {
            user = new ApplicationUser
            {
                UserName = normalizedEmail,
                Email = normalizedEmail,
                FirstName = firstName.Trim(),
                LastName = lastName.Trim(),
                EmailConfirmed = false,
            };
            var created = await _userManager.CreateAsync(user);
            if (!created.Succeeded)
            {
                return Failure(created);
            }
        }

        // Brygga: se kommentaren på IStaffIdentityService. Klinikadministratören
        // behöver den gamla globala rollen tills de endpoints som fortfarande
        // frågar efter den har flyttats till medlemskapskontroll. Rollen läggs
        // bara till — ingen befintlig roll tas bort, så en inbjudan kan aldrig
        // sänka någons behörighet.
        var identityRole = role == StaffInvitationRole.OrganizationAdministrator
            ? "Admin"
            : "Employee";
        if (!await _userManager.IsInRoleAsync(user, identityRole))
        {
            var roleResult = await _userManager.AddToRoleAsync(user, identityRole);
            if (!roleResult.Succeeded)
            {
                return Failure(roleResult);
            }
        }

        if (user.EmailConfirmed)
        {
            return OperationResult<StaffIdentityProvisioning>.Success(new StaffIdentityProvisioning(
                user.Id,
                user.Email!,
                user.FirstName,
                StaffIdentityDelivery.AccessGranted,
                Token: null));
        }

        var token = await _userManager.GenerateUserTokenAsync(
            user,
            TokenOptions.DefaultProvider,
            InvitationPurpose);
        return OperationResult<StaffIdentityProvisioning>.Success(new StaffIdentityProvisioning(
            user.Id,
            user.Email!,
            user.FirstName,
            StaffIdentityDelivery.Invitation,
            token));
    }

    public async Task<OperationResult> AcceptInvitationAsync(
        string userId,
        string token,
        string password,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await _userManager.FindByIdAsync(userId);
        if (user == null || user.IsDeleted ||
            (!await _userManager.IsInRoleAsync(user, "Employee") &&
             !await _userManager.IsInRoleAsync(user, "Admin")) ||
            !await _userManager.VerifyUserTokenAsync(
                user,
                TokenOptions.DefaultProvider,
                InvitationPurpose,
                token))
        {
            return OperationResult.Failure(InvalidInvitationMessage);
        }

        var resetToken = await _userManager.GeneratePasswordResetTokenAsync(user);
        var passwordResult = await _userManager.ResetPasswordAsync(user, resetToken, password);
        if (!passwordResult.Succeeded)
        {
            return ToFailure(passwordResult);
        }

        user.EmailConfirmed = true;
        var updateResult = await _userManager.UpdateAsync(user);
        return updateResult.Succeeded ? OperationResult.Success() : ToFailure(updateResult);
    }

    private static OperationResult<StaffIdentityProvisioning> Failure(IdentityResult result) =>
        OperationResult<StaffIdentityProvisioning>.Failure(FormatErrors(result));

    private static OperationResult ToFailure(IdentityResult result) =>
        OperationResult.Failure(FormatErrors(result));

    private static string FormatErrors(IdentityResult result)
    {
        var error = string.Join(" ", result.Errors.Select(item => item.Description));
        return string.IsNullOrWhiteSpace(error) ? "Identity operation failed." : error;
    }
}
