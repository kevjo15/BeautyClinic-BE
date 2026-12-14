using MediatR;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;

namespace Application_Layer.Queries.BookingQueries.GetAllBookings
{
    public class GetAllBookingsQueryHandler : IRequestHandler<GetAllBookingsQuery, List<BookingDTO>>
    {
        private readonly IBookingRepository _bookingRepository;
        private readonly IApplicationMapper _mapper;
        private readonly IBookingAuthorizationService _authorization;

        public GetAllBookingsQueryHandler(
            IBookingRepository bookingRepository,
            IApplicationMapper mapper,
            IBookingAuthorizationService authorization)
        {
            _bookingRepository = bookingRepository;
            _mapper = mapper;
            _authorization = authorization;
        }

        public async Task<List<BookingDTO>> Handle(GetAllBookingsQuery request, CancellationToken cancellationToken)
        {
            _authorization.EnsureCanManageBookings();
            var bookings = await _bookingRepository.GetAllAsync();
            return _mapper.ToBookingDtoList(bookings);
        }
    }
}
