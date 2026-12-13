using API_Layer.Tenancy;
using API_Layer.Middleware;
using Application_Layer.Commands.GuestBookingCommands.CancelManagedBooking;
using Application_Layer.Commands.GuestBookingCommands.CreateGuestBooking;
using Application_Layer.Commands.GuestBookingCommands.RescheduleManagedBooking;
using Application_Layer.Commands.GuestBookingCommands.ResendManagementLinks;
using Application_Layer.Commands.GuestBookingCommands.StartGuestBookingSession;
using Application_Layer.Commands.GuestBookingCommands.VerifyGuestBookingSession;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Queries.GuestBookingQueries.GetManagedBooking;
using Application_Layer.Queries.GuestBookingQueries.GetManagedBookingAvailability;
using Application_Layer.Queries.GuestBookingQueries.GetManagedBookingCalendar;
using Application_Layer.Queries.GuestBookingQueries.GetPublicBookableEmployees;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace API_Layer.Controllers;

/// <summary>
/// ADR 0022: publik gästbokning. Tenant, Organization och Location resolvas av
/// servern precis som för den anonyma katalogen och tillgängligheten — inget
/// scope-fält accepteras från klienten.
/// </summary>
[Route("api/public")]
[ApiController]
[AllowAnonymous]
public sealed class PublicGuestBookingController : BaseApiController
{
    /// <summary>Hanteringstoken skickas i Authorization-headern, aldrig i frågesträngen.</summary>
    private const string ManagementScheme = "BookingToken";

    private readonly BookingRequestDispatcher _mediator;

    public PublicGuestBookingController(BookingRequestDispatcher mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    /// Valbara medarbetare för en behandling. Den inloggade motsvarigheten
    /// (`/api/users/employees`) bär personalens e-post och förblir skyddad.
    /// </summary>
    [HttpGet("booking/employees")]
    [EnableRateLimiting(RateLimitingExtensions.GuestBookingPolicy)]
    public async Task<ActionResult<List<PublicEmployeeDTO>>> GetBookableEmployees(
        [FromQuery] Guid serviceId,
        CancellationToken cancellationToken)
    {
        var employees = await _mediator.SendAsync(
            new GetPublicBookableEmployeesQuery(serviceId), cancellationToken);
        return Ok(employees);
    }

    [HttpPost("booking-sessions")]
    [EnableRateLimiting(RateLimitingExtensions.GuestVerificationPolicy)]
    public async Task<ActionResult<GuestBookingSessionDTO>> StartSession(
        [FromBody] StartGuestBookingSessionRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.SendAsync(
            new StartGuestBookingSessionCommand(
                request.ServiceId,
                request.EmployeeId,
                request.StartTime,
                request.Contact ?? new GuestContactDTO()),
            cancellationToken);
        return HandleResult(result);
    }

    [HttpPost("booking-sessions/{sessionId:guid}/verify")]
    [EnableRateLimiting(RateLimitingExtensions.GuestVerificationPolicy)]
    public async Task<ActionResult<GuestVerificationResultDTO>> Verify(
        Guid sessionId,
        [FromBody] VerifyGuestBookingSessionRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.SendAsync(
            new VerifyGuestBookingSessionCommand(sessionId, request.Code ?? string.Empty),
            cancellationToken);
        return HandleResult(result);
    }

    [HttpPost("booking-sessions/{sessionId:guid}/book")]
    [EnableRateLimiting(RateLimitingExtensions.GuestBookingPolicy)]
    public async Task<ActionResult<GuestBookingCreatedDTO>> Book(
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.SendAsync(new CreateGuestBookingCommand(sessionId), cancellationToken);
        return HandleResult(result);
    }

    /// <summary>
    /// Skickar om hanteringslänken till en gäst som förlorat sitt mejl.
    ///
    /// Svaret är alltid detsamma, även när adressen saknar bokningar och även
    /// när utskicket misslyckas — annars kan vem som helst ta reda på vilka som
    /// är kunder hos kliniken. Verifieringsgränsen används som begränsning
    /// eftersom anropet leder till ett mejl.
    /// </summary>
    [HttpPost("bookings/manage/resend")]
    [EnableRateLimiting(RateLimitingExtensions.GuestVerificationPolicy)]
    public async Task<IActionResult> ResendManagementLinks(
        [FromBody] ResendManagementLinksRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.SendAsync(
            new ResendManagementLinksCommand(request.Email ?? string.Empty), cancellationToken);

        return HandleResult(result, _ => Accepted(new
        {
            message = "Om adressen har en kommande bokning skickar vi länken dit."
        }));
    }

    [HttpGet("bookings/manage")]
    [EnableRateLimiting(RateLimitingExtensions.GuestBookingPolicy)]
    public async Task<ActionResult<GuestBookingDTO>> GetManagedBooking(CancellationToken cancellationToken)
    {
        var result = await _mediator.SendAsync(
            new GetManagedBookingQuery(ReadManagementToken()), cancellationToken);
        return HandleResult(result);
    }

    /// <summary>Lediga tider för den egna bokningens behandling och medarbetare.</summary>
    [HttpGet("bookings/manage/availability")]
    [EnableRateLimiting(RateLimitingExtensions.GuestBookingPolicy)]
    public async Task<ActionResult<List<AvailableTimeSlotDTO>>> GetManagedBookingAvailability(
        [FromQuery] DateTime date,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.SendAsync(
            new GetManagedBookingAvailabilityQuery(ReadManagementToken(), date), cancellationToken);
        return HandleResult(result);
    }

    /// <summary>
    /// Flyttar bokningen till en ny tid. Den gamla tiden släpps först när den
    /// nya är tagen, så kunden aldrig står utan tid.
    /// </summary>
    [HttpPut("bookings/manage")]
    [EnableRateLimiting(RateLimitingExtensions.GuestBookingPolicy)]
    public async Task<ActionResult<GuestBookingDTO>> RescheduleManagedBooking(
        [FromBody] RescheduleManagedBookingRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.SendAsync(
            new RescheduleManagedBookingCommand(ReadManagementToken(), request.StartTime),
            cancellationToken);
        return HandleResult(result);
    }

    [HttpGet("bookings/manage/calendar")]
    [EnableRateLimiting(RateLimitingExtensions.GuestBookingPolicy)]
    public async Task<ActionResult> GetManagedBookingCalendar(CancellationToken cancellationToken)
    {
        var result = await _mediator.SendAsync(
            new GetManagedBookingCalendarQuery(ReadManagementToken()), cancellationToken);
        return HandleResult(result, file => File(
            System.Text.Encoding.UTF8.GetBytes(file.Content),
            CalendarInvite.ContentType,
            file.FileName));
    }

    [HttpDelete("bookings/manage")]
    [EnableRateLimiting(RateLimitingExtensions.GuestBookingPolicy)]
    public async Task<ActionResult> CancelManagedBooking(CancellationToken cancellationToken)
    {
        var result = await _mediator.SendAsync(
            new CancelManagedBookingCommand(ReadManagementToken()), cancellationToken);
        return HandleResult(result, () => Ok(new { message = "Bokningen är avbokad." }));
    }

    private string ReadManagementToken()
    {
        var header = Request.Headers.Authorization.ToString();
        return header.StartsWith(ManagementScheme + " ", StringComparison.OrdinalIgnoreCase)
            ? header[(ManagementScheme.Length + 1)..].Trim()
            : string.Empty;
    }
}

public sealed class StartGuestBookingSessionRequest
{
    public Guid ServiceId { get; set; }
    public string EmployeeId { get; set; } = string.Empty;
    public DateTime StartTime { get; set; }
    public GuestContactDTO? Contact { get; set; }
}

public sealed class VerifyGuestBookingSessionRequest
{
    public string? Code { get; set; }
}

public sealed class RescheduleManagedBookingRequest
{
    public DateTime StartTime { get; set; }
}

public sealed class ResendManagementLinksRequest
{
    public string? Email { get; set; }
}
