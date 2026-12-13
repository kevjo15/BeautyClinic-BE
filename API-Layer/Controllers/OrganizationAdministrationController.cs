using Application_Layer.Interfaces;
using Application_Layer.Commands.OrganizationAdministration.ConnectMerchantAccount;
using Application_Layer.Commands.OrganizationAdministration.CreateLocation;
using Application_Layer.Commands.OrganizationAdministration.InviteStaff;
using Application_Layer.Commands.OrganizationAdministration.SetEmployeeLocationMembership;
using Application_Layer.Commands.OrganizationAdministration.UpdateLocation;
using Application_Layer.Commands.OrganizationAdministration.UpdateOrganizationProfile;
using Application_Layer.Commands.OrganizationAdministration.UploadOrganizationLogo;
using Application_Layer.DTOs;
using Application_Layer.Queries.AuditQueries.GetAuditLog;
using Application_Layer.Queries.OrganizationAdministration.GetManagedLocations;
using Application_Layer.Queries.OrganizationAdministration.GetMerchantAccountStatus;
using Application_Layer.Queries.OrganizationAdministration.GetLocationReadiness;
using Application_Layer.Queries.OrganizationAdministration.GetOrganizationStaff;
using Application_Layer.Queries.OrganizationAdministration.GetOrganizationProfile;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace API_Layer.Controllers;

[Route("api/admin/organization")]
[ApiController]
[Authorize]
public sealed class OrganizationAdministrationController : BaseApiController
{
    private readonly IMediator _mediator;

    public OrganizationAdministrationController(IMediator mediator)
    {
        _mediator = mediator;
    }

    /// <summary>ADR 0005: klinikens betalningsstatus. Läser bara sparat tillstånd.</summary>
    [HttpGet("payments")]
    public async Task<ActionResult<MerchantAccountStatusDTO>> GetPaymentStatus(
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetMerchantAccountStatusQuery(), cancellationToken);
        return HandleResult(result);
    }

    /// <summary>
    /// Startar kopplingen och returnerar adressen kliniken ska skickas till.
    /// Ett avbrutet försök kan återupptas — kontot återanvänds.
    /// </summary>
    [HttpPost("payments/connect")]
    public async Task<ActionResult<MerchantOnboardingLinkDTO>> ConnectPayments(
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new ConnectMerchantAccountCommand(), cancellationToken);
        return HandleResult(result);
    }

    /// <summary>Läser om Stripes bedömning efter att kliniken varit hos Stripe.</summary>
    [HttpPost("payments/refresh")]
    public async Task<ActionResult<MerchantAccountStatusDTO>> RefreshPaymentStatus(
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new RefreshMerchantAccountCommand(), cancellationToken);
        return HandleResult(result);
    }

    [HttpGet("locations")]
    public async Task<ActionResult<IReadOnlyList<ManagedLocationDTO>>> GetLocations(
        CancellationToken cancellationToken)
    {
        return Ok(await _mediator.Send(new GetManagedLocationsQuery(), cancellationToken));
    }

    [HttpGet("profile")]
    public async Task<ActionResult<OrganizationProfileDTO>> GetProfile(
        CancellationToken cancellationToken) =>
        Ok(await _mediator.Send(new GetOrganizationProfileQuery(), cancellationToken));

    [HttpPut("profile")]
    public async Task<ActionResult<OrganizationProfileDTO>> UpdateProfile(
        [FromBody] UpdateOrganizationProfileRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new UpdateOrganizationProfileCommand(
            request.Name,
            request.ContactEmail,
            request.ContactPhone), cancellationToken);
        return HandleResult(result);
    }

    [HttpPost("profile/logo")]
    [RequestSizeLimit(UploadLimits.MaxImageUploadRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = UploadLimits.MaxImageUploadRequestBytes)]
    public async Task<ActionResult<OrganizationProfileDTO>> UploadLogo(
        IFormFile file,
        CancellationToken cancellationToken)
    {
        if (file is null) return BadRequest("file is required");
        await using var stream = file.OpenReadStream();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, cancellationToken);
        var result = await _mediator.Send(new UploadOrganizationLogoCommand(
            new FileUploadRequest(
                file.FileName,
                file.ContentType ?? "application/octet-stream",
                memory.ToArray())), cancellationToken);
        return HandleResult(result);
    }

    /// <summary>
    /// Klinikens egen händelselogg. Bara organisationsadministratörer, bara den
    /// egna kliniken, och läsningen antecknas själv — kan den inte antecknas
    /// serveras loggen inte.
    /// </summary>
    [HttpGet("audit")]
    public async Task<ActionResult<AuditLogPageDTO>> GetAuditLog(
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] string? action,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(
            new GetAuditLogQuery(from, to, action, page, pageSize), cancellationToken);
        return HandleResult(result);
    }

    [HttpPost("locations")]
    public async Task<ActionResult<ManagedLocationDTO>> CreateLocation(
        [FromBody] CreateLocationRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new CreateLocationCommand(
                request.Name,
                request.Slug,
                request.TimeZoneId,
                request.AddressLine1,
                request.AddressLine2,
                request.PostalCode,
                request.City,
                request.CountryCode,
                request.ContactEmail,
                request.ContactPhone,
                request.VisitInstructions),
            cancellationToken);
        return HandleResult(result, location => CreatedAtAction(
            nameof(GetLocations),
            routeValues: null,
            value: location));
    }

    [HttpPut("locations/{locationId:guid}")]
    public async Task<ActionResult<ManagedLocationDTO>> UpdateLocation(
        Guid locationId,
        [FromBody] UpdateLocationRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new UpdateLocationCommand(
            locationId,
            request.Name,
            request.Slug,
            request.TimeZoneId,
            request.AddressLine1,
            request.AddressLine2,
            request.PostalCode,
            request.City,
            request.CountryCode,
            request.ContactEmail,
            request.ContactPhone,
            request.VisitInstructions,
            request.IsPublic), cancellationToken);
        return HandleResult(result);
    }

    [HttpGet("staff")]
    public async Task<ActionResult<IReadOnlyList<OrganizationStaffMemberDTO>>> GetStaff(
        CancellationToken cancellationToken)
    {
        return Ok(await _mediator.Send(new GetOrganizationStaffQuery(), cancellationToken));
    }

    /// <summary>
    /// Utelämnad roll betyder Employee — samma beteende som innan fältet fanns,
    /// så en äldre klient fortsätter fungera. En roll som inte går att tolka
    /// avvisas i stället för att tyst bli den lägsta.
    /// </summary>
    private static bool TryParseInvitationRole(string? value, out StaffInvitationRole role)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            role = StaffInvitationRole.Employee;
            return true;
        }

        return Enum.TryParse(value.Trim(), ignoreCase: true, out role)
            && Enum.IsDefined(role);
    }

    [HttpPost("staff/invitations")]
    public async Task<ActionResult<StaffInvitationResultDTO>> InviteStaff(
        [FromBody] InviteStaffRequest request,
        CancellationToken cancellationToken)
    {
        // Rollen tas emot som text så att kontraktet går att läsa i en logg och
        // i frontend. En global enum-konverterare hade ändrat serialiseringen
        // för hela API:t, vilket är för brett för att införa här.
        if (!TryParseInvitationRole(request.Role, out var role))
        {
            return BadRequest(new { error = "Behörigheten kunde inte tolkas." });
        }

        var result = await _mediator.Send(new InviteStaffCommand(
            request.LocationId,
            request.FirstName,
            request.LastName,
            request.Email,
            role), cancellationToken);
        return HandleResult(result);
    }

    [HttpGet("locations/{locationId:guid}/readiness")]
    public async Task<ActionResult<LocationReadinessDTO>> GetLocationReadiness(
        Guid locationId,
        CancellationToken cancellationToken)
    {
        var readiness = await _mediator.Send(
            new GetLocationReadinessQuery(locationId), cancellationToken);
        return readiness == null ? NotFound() : Ok(readiness);
    }

    [HttpPut("locations/{locationId:guid}/staff/{userId}")]
    public async Task<IActionResult> AssignEmployee(
        Guid locationId,
        string userId,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new SetEmployeeLocationMembershipCommand(locationId, userId, IsAssigned: true),
            cancellationToken);
        return HandleResult(result);
    }

    [HttpDelete("locations/{locationId:guid}/staff/{userId}")]
    public async Task<IActionResult> RemoveEmployee(
        Guid locationId,
        string userId,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new SetEmployeeLocationMembershipCommand(locationId, userId, IsAssigned: false),
            cancellationToken);
        return HandleResult(result);
    }
}

public sealed record CreateLocationRequest(
    string Name,
    string? Slug,
    string TimeZoneId,
    string AddressLine1,
    string? AddressLine2,
    string PostalCode,
    string City,
    string CountryCode,
    string? ContactEmail,
    string? ContactPhone,
    string? VisitInstructions);

public sealed record UpdateLocationRequest(
    string Name,
    string? Slug,
    string TimeZoneId,
    string AddressLine1,
    string? AddressLine2,
    string PostalCode,
    string City,
    string CountryCode,
    string? ContactEmail,
    string? ContactPhone,
    string? VisitInstructions,
    bool IsPublic);

/// <summary>Färgerna ingår inte: se UpdateOrganizationProfileCommand.</summary>
public sealed record UpdateOrganizationProfileRequest(
    string Name,
    string? ContactEmail,
    string? ContactPhone);
/// <summary>
/// <see cref="Role"/> utelämnas av äldre klienter och blir då Employee, alltså
/// samma beteende som innan rollen fanns.
/// </summary>
public sealed record InviteStaffRequest(
    Guid LocationId,
    string FirstName,
    string LastName,
    string Email,
    string? Role = null);
