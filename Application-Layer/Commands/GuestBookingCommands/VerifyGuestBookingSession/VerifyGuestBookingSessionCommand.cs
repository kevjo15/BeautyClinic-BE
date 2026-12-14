using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.GuestBookingCommands.VerifyGuestBookingSession;

/// <summary>
/// ADR 0022 steg 3. Verifieringen ger åtkomst till exakt denna väntande session
/// — den loggar aldrig in besökaren och skapar ingen plattformssession.
/// </summary>
public sealed record VerifyGuestBookingSessionCommand(
    Guid SessionId,
    string Code) : IRequest<OperationResult<GuestVerificationResultDTO>>;
