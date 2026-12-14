using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Queries.GuestBookingQueries.GetManagedBooking;

/// <summary>
/// ADR 0022 steg 7. Endast token är auktoritet; ett rått boknings-ID accepteras
/// inte här och kan inte heller härledas ur svaret.
/// </summary>
public sealed record GetManagedBookingQuery(string Token)
    : IRequest<OperationResult<GuestBookingDTO>>;
