using MediatR;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Domain_Layer.Common;

namespace Application_Layer.Queries.BookingQueries.GetBookingById
{
    public class GetBookingByIdQueryHandler : IRequestHandler<GetBookingByIdQuery, OperationResult<BookingDTO>>
    {
        private readonly IBookingRepository _bookingRepository;
        private readonly IApplicationMapper _mapper;
        private readonly IBookingAuthorizationService _authorization;
        private readonly ICustomerRecordRepository _customers;

        public GetBookingByIdQueryHandler(
            IBookingRepository bookingRepository,
            IApplicationMapper mapper,
            IBookingAuthorizationService authorization, ICustomerRecordRepository customers)
        {
            _bookingRepository = bookingRepository;
            _mapper = mapper;
            _authorization = authorization;
            _customers = customers;
        }

        public async Task<OperationResult<BookingDTO>> Handle(GetBookingByIdQuery request, CancellationToken cancellationToken)
        {
            var booking = await _bookingRepository.GetByIdAsync(request.Id);

            if (booking == null)
            {
                return OperationResult<BookingDTO>.Failure(
                    $"Booking with ID {request.Id} was not found.",
                    OperationFailureType.NotFound);
            }

            if (!await Application_Layer.Common.BookingOwnership.IsOwnedByAsync(booking, request.RequestingUserId, _customers))
            {
                if (request.CanManageBooking)
                {
                    _authorization.EnsureCanManageBookings();
                }
                else
                {
                    return OperationResult<BookingDTO>.Failure(
                        $"Booking with ID {request.Id} was not found.",
                        OperationFailureType.NotFound);
                }
            }

            return OperationResult<BookingDTO>.Success(_mapper.ToBookingDto(booking));
        }
    }
}
