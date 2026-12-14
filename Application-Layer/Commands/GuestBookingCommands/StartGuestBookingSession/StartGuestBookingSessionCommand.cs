using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.GuestBookingCommands.StartGuestBookingSession;

/// <summary>
/// ADR 0022. Klienten skickar aldrig Tenant, Organization, Location, pris eller
/// varaktighet — servern härleder allt från den resolvade scopen och tjänsten.
/// </summary>
public sealed record StartGuestBookingSessionCommand(
    Guid ServiceId,
    string EmployeeId,
    DateTime StartTime,
    GuestContactDTO Contact) : IRequest<OperationResult<GuestBookingSessionDTO>>;
