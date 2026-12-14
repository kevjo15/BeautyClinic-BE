using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using MediatR;

namespace Application_Layer.Queries.BookingQueries.GetEmployeeBookings
{
    public class GetEmployeeBookingsQueryHandler : IRequestHandler<GetEmployeeBookingsQuery, List<BookingDTO>>
    {
        private readonly IBookingRepository _bookingRepository;
        private readonly IApplicationMapper _mapper;
        private readonly IBookingAuthorizationService _authorization;

        public GetEmployeeBookingsQueryHandler(
            IBookingRepository bookingRepository,
            IApplicationMapper mapper,
            IBookingAuthorizationService authorization)
        {
            _bookingRepository = bookingRepository;
            _mapper = mapper;
            _authorization = authorization;
        }

        public async Task<List<BookingDTO>> Handle(GetEmployeeBookingsQuery request, CancellationToken cancellationToken)
        {
            _authorization.EnsureCanManageBookings();
            var bookings = await _bookingRepository.GetByEmployeeAndRangeAsync(request.EmployeeId, request.From, request.To);
            return _mapper.ToBookingDtoList(bookings);
        }
    }
}
