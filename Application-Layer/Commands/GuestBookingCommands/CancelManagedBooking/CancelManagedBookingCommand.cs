using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.GuestBookingCommands.CancelManagedBooking;

/// <summary>
/// ADR 0022 steg 7. Avbokning via hanteringslänk. Servern laddar bokningen ur
/// tokenet — anroparen kan inte peka ut någon annan bokning.
/// </summary>
public sealed record CancelManagedBookingCommand(string Token) : IRequest<OperationResult>;
