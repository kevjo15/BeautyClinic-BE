using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.GuestBookingCommands.ResendManagementLinks;

/// <summary>
/// Gästen ber om sin hanteringslänk igen. Svaret är alltid detsamma, oavsett om
/// adressen har bokningar — annars vore endpointen ett sätt att ta reda på vem
/// som är kund hos kliniken.
/// </summary>
public sealed record ResendManagementLinksCommand(string Email)
    : IRequest<OperationResult<Unit>>;
