using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.GuestBookingCommands.RescheduleManagedBooking;

/// <summary>
/// ADR 0022: flyttar den token-bundna bokningen till en ny tid. Behandling och
/// medarbetare ändras inte — en annan behandling har ett annat pris och är en
/// ny bokning. Den gamla tiden släpps först när den nya är tagen.
/// </summary>
public sealed record RescheduleManagedBookingCommand(string Token, DateTime StartTime)
    : IRequest<OperationResult<GuestBookingDTO>>;
