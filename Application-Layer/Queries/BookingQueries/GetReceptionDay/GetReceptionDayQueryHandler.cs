using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using MediatR;

namespace Application_Layer.Queries.BookingQueries.GetReceptionDay;

public sealed class GetReceptionDayQueryHandler
    : IRequestHandler<GetReceptionDayQuery, List<BookingDTO>>
{
    private readonly IBookingRepository _bookings;
    private readonly IBookingAuthorizationService _authorization;
    private readonly IApplicationMapper _mapper;

    public GetReceptionDayQueryHandler(
        IBookingRepository bookings,
        IBookingAuthorizationService authorization,
        IApplicationMapper mapper)
    {
        _bookings = bookings;
        _authorization = authorization;
        _mapper = mapper;
    }

    public async Task<List<BookingDTO>> Handle(
        GetReceptionDayQuery request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanOperateReception();
        var start = request.Date.ToDateTime(TimeOnly.MinValue);
        var rows = await _bookings.GetByDateRangeAsync(
            start, start.AddDays(1), includeCancelled: true);
        return _mapper.ToBookingDtoList(rows.OrderBy(row => row.StartTime).ToList());
    }
}
