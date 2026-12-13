using Application_Layer.Commands.CustomerRecordCommands.LinkCustomerRecord;
using Application_Layer.Commands.UserCommands.Avatar.DeleteMyAvatar;
using Application_Layer.Commands.UserCommands.Avatar.UploadMyAvatar;
using Application_Layer.Commands.UserCommands.DeleteMyAccount;
using Application_Layer.Commands.UserCommands.Update;
using Application_Layer.Commands.UserCommands.UpdatePassword;
using Application_Layer.DTOs;
using Application_Layer.Queries.CustomerRecordQueries.GetCustomerRecordLinkStatus;
using Application_Layer.Queries.UserQueries.GetMyBusinessContext;
using Application_Layer.Queries.UserQueries.GetMyBusinessLocations;
using Application_Layer.Queries.UserQueries.GetMyProfile;
using Application_Layer.Queries.UserQueries.GetUserName;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using API_Layer.Tenancy;
using Application_Layer.Interfaces;

namespace API_Layer.Controllers;

[Route("api/me")]
[ApiController]
[Authorize]
public class MeController : BaseApiController
{
    private readonly IMediator _mediator;
    private readonly IBusinessScopeResolver _businessScopeResolver;
    private readonly BusinessScopeSelectionCookie _selectionCookie;

    public MeController(
        IMediator mediator,
        IBusinessScopeResolver businessScopeResolver,
        BusinessScopeSelectionCookie selectionCookie)
    {
        _mediator = mediator;
        _businessScopeResolver = businessScopeResolver;
        _selectionCookie = selectionCookie;
    }

    [HttpPut("profile")]
    public async Task<IActionResult> UpdateUserProfile([FromBody] UpdateUserProfileDTO updateUserProfileDTO)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized("User is not logged in.");

        var result = await _mediator.Send(new UpdateUserProfileCommand(userId, updateUserProfileDTO));
        return HandleResult(result);
    }

    [HttpPut("password")]
    public async Task<IActionResult> UpdatePassword([FromBody] UpdatePasswordDTO updatePasswordDTO)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

        var result = await _mediator.Send(new UpdatePasswordCommand(userId, updatePasswordDTO));
        return HandleResult(result, () => Ok("Password updated successfully."));
    }

    [HttpGet]
    public async Task<IActionResult> GetUser()
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

        var email = GetClaimValue(ClaimTypes.Email);
        var roles = User.FindAll(ClaimTypes.Role).Select(claim => claim.Value).ToArray();
        var role = new[] { "Admin", "Employee", "Customer" }
            .FirstOrDefault(candidate => roles.Contains(candidate, StringComparer.OrdinalIgnoreCase))
            ?? roles.Order(StringComparer.Ordinal).FirstOrDefault();

        var profile = await _mediator.Send(new GetMyProfileQuery(userId));
        if (profile is null)
        {
            // Token is valid but the user row is gone — fall back to claims only.
            return Ok(new UserProfileDTO { UserId = userId, Email = email, Role = role });
        }

        profile.Role = role;
        return Ok(profile);
    }

    /// <summary>
    /// Returns the active server-resolved Tenant, Organization and Location for
    /// display/bootstrap. The client cannot select scope through this endpoint.
    /// </summary>
    [HttpGet("business-context")]
    public async Task<ActionResult<BusinessContextDTO>> GetBusinessContext(
        CancellationToken cancellationToken)
    {
        return Ok(await _mediator.Send(new GetMyBusinessContextQuery(), cancellationToken));
    }

    /// <summary>
    /// Lists active locations the current staff identity may select. The list is
    /// orientation only; the switch endpoint revalidates its target.
    /// </summary>
    [HttpGet("business-context/locations")]
    public async Task<ActionResult<IReadOnlyList<BusinessLocationOptionDTO>>> GetBusinessLocations(
        CancellationToken cancellationToken)
    {
        return Ok(await _mediator.Send(new GetMyBusinessLocationsQuery(), cancellationToken));
    }

    /// <summary>
    /// Selects an active location after exact server-side membership validation.
    /// The protected cookie is a hint and is revalidated on every request/hub scope.
    /// </summary>
    [HttpPut("business-context/location")]
    public async Task<IActionResult> SelectBusinessLocation(
        [FromBody] SelectBusinessLocationRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized();
        if (request.LocationId == Guid.Empty)
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Invalid location selection",
                Detail = "locationId is required.",
                Status = StatusCodes.Status400BadRequest,
            });
        }

        var selectedScope = await _businessScopeResolver.ResolveLocationAsync(
            userId,
            request.LocationId,
            cancellationToken);
        if (selectedScope is null)
        {
            return NotFound();
        }

        _selectionCookie.WriteLocation(HttpContext, userId, selectedScope.LocationId);
        return NoContent();
    }

    [HttpPost("avatar")]
    [RequestSizeLimit(UploadLimits.MaxImageUploadRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = UploadLimits.MaxImageUploadRequestBytes)]
    public async Task<IActionResult> UploadAvatar(IFormFile file, CancellationToken ct)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized();
        if (file is null) return BadRequest("file is required");

        await using var stream = file.OpenReadStream();
        using var memoryStream = new MemoryStream();
        await stream.CopyToAsync(memoryStream, ct);

        var upload = new FileUploadRequest(
            file.FileName,
            file.ContentType ?? "application/octet-stream",
            memoryStream.ToArray());

        var result = await _mediator.Send(new UploadMyAvatarCommand(userId, upload), ct);
        return HandleResult(result);
    }

    [HttpDelete("avatar")]
    public async Task<IActionResult> DeleteAvatar(CancellationToken ct)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

        var result = await _mediator.Send(new DeleteMyAvatarCommand(userId), ct);
        return HandleResult(result, () => Ok(new { message = "Profilbilden har tagits bort." }));
    }

    /// <summary>
    /// ADR 0022: kan det inloggade kontot kopplas till klinikens kundpost?
    /// Svaret säger bara om en koppling är möjlig, aldrig vad kliniken har
    /// registrerat om personen.
    /// </summary>
    [HttpGet("customer-record")]
    public async Task<IActionResult> GetCustomerRecordLink(CancellationToken ct)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

        var result = await _mediator.Send(new GetCustomerRecordLinkStatusQuery(userId), ct);
        return HandleResult(result);
    }

    /// <summary>
    /// Kopplar kontot till klinikens kundpost. Kunden pekar aldrig ut posten —
    /// servern matchar på kontots egen bekräftade e-post och kopplar bara vid en
    /// entydig träff.
    /// </summary>
    [HttpPost("customer-record/link")]
    public async Task<IActionResult> LinkCustomerRecord(CancellationToken ct)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

        var result = await _mediator.Send(new LinkCustomerRecordCommand(userId), ct);
        return HandleResult(result);
    }

    [HttpGet("name")]
    public async Task<IActionResult> GetUserName()
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

        var userNameDto = await _mediator.Send(new GetUserNameQuery(userId));
        return userNameDto is null ? NotFound($"User with ID {userId} was not found.") : Ok(userNameDto);
    }

    /// <summary>GDPR-radering av det egna kontot (anonymiserar; bokningar behålls).</summary>
    [HttpDelete]
    public async Task<IActionResult> DeleteAccount(CancellationToken ct)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

        var result = await _mediator.Send(new DeleteMyAccountCommand(userId), ct);
        return HandleResult(result, () =>
        {
            // Rensa den nu inaktuella refresh-cookien. Attributen måste spegla dem
            // den sattes med (path /api/auth, Secure/SameSite i prod) — annars
            // matchar inte browsern cookien och den blir kvar (om än redan återkallad).
            var isProduction = !string.Equals(
                Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"),
                "Development", StringComparison.OrdinalIgnoreCase);

            Response.Cookies.Delete("refreshToken", new CookieOptions
            {
                HttpOnly = true,
                Secure = isProduction,
                SameSite = isProduction ? SameSiteMode.None : SameSiteMode.Lax,
                Path = "/api/auth",
            });
            return Ok(new { message = "Ditt konto har raderats." });
        });
    }
}

public sealed record SelectBusinessLocationRequest(Guid LocationId);
