using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.GuestBookingCommands.CreateGuestBooking;

/// <summary>
/// ADR 0022 steg 5–6. Sessionen är den enda referensen: tjänst, medarbetare,
/// tid, kontaktuppgifter och scope hämtas från servern, aldrig från anropet.
/// </summary>
public sealed record CreateGuestBookingCommand(Guid SessionId)
    : IRequest<OperationResult<GuestBookingCreatedDTO>>;
