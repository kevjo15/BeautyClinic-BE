using Application_Layer.DTOs;
using MediatR;

namespace Application_Layer.Queries.BookingQueries.GetReceptionDay;

public sealed record GetReceptionDayQuery(DateOnly Date) : IRequest<List<BookingDTO>>;
