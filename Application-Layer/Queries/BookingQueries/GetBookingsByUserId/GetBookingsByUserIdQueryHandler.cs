using MediatR;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Application_Layer.DTOs;
using Domain_Layer.Models.SaaS;

public class GetBookingsByUserIdQueryHandler : IRequestHandler<GetBookingsByUserIdQuery, List<BookingDTO>>
{
    private readonly IBookingRepository _bookingRepository;
    private readonly IApplicationMapper _mapper;
    private readonly IBookingAuthorizationService _authorization;
    private readonly IAuditEventWriter _audit;

    public GetBookingsByUserIdQueryHandler(
        IBookingRepository bookingRepository,
        IApplicationMapper mapper,
        IBookingAuthorizationService authorization,
        IAuditEventWriter audit)
    {
        _bookingRepository = bookingRepository;
        _mapper = mapper;
        _authorization = authorization;
        _audit = audit;
    }

    public async Task<List<BookingDTO>> Handle(GetBookingsByUserIdQuery request, CancellationToken cancellationToken)
    {
        // Kundens egen läsning auditeras inte — bara personal som läser en
        // annan persons historik är en känslig kunddataåtkomst (ADR 0011).
        if (request.RequireManagementAccess)
        {
            try
            {
                _authorization.EnsureCanManageBookings();
            }
            catch (BusinessAccessDeniedException)
            {
                await _audit.AppendBestEffortAsync(new AuditEventDraft(
                    AuditActions.CustomerBookingsViewed,
                    AuditTargetTypes.CustomerBookings,
                    request.UserId,
                    AuditOutcome.Denied,
                    IncludeLocation: true), cancellationToken);
                throw;
            }
        }

        var bookings = request.RequireManagementAccess
            ? await _bookingRepository.GetByUserIdAsync(request.UserId)
            : await _bookingRepository.GetOwnedAcrossLocationsAsync(request.UserId);

        if (request.RequireManagementAccess)
        {
            await _audit.AppendBestEffortAsync(new AuditEventDraft(
                AuditActions.CustomerBookingsViewed,
                AuditTargetTypes.CustomerBookings,
                request.UserId,
                AuditOutcome.Success,
                AuditMetadata.CustomerBookings(bookings.Count),
                IncludeLocation: true), cancellationToken);
        }

        return _mapper.ToBookingDtoList(bookings);
    }
}
