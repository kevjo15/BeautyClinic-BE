using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Queries.GuestBookingQueries.GetManagedBookingAvailability;

/// <summary>
/// Lediga tider för den token-bundna bokningens egen behandling och medarbetare.
/// Klienten skickar bara ett datum — behandling och medarbetare härleds av
/// servern, så inga interna ID:n behöver lämna den publika projektionen.
/// </summary>
public sealed record GetManagedBookingAvailabilityQuery(string Token, DateTime Date)
    : IRequest<OperationResult<List<AvailableTimeSlotDTO>>>;
