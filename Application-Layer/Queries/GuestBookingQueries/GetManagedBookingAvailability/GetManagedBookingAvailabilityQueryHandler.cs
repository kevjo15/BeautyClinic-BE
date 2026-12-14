using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Queries.BookingQueries.GetAvailableTimeSlots;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Queries.GuestBookingQueries.GetManagedBookingAvailability;

public sealed class GetManagedBookingAvailabilityQueryHandler
    : IRequestHandler<GetManagedBookingAvailabilityQuery, OperationResult<List<AvailableTimeSlotDTO>>>
{
    private readonly IBookingManagementGrantRepository _grants;
    private readonly IGuestSecretProtector _secrets;
    private readonly IAuditEventWriter _audit;
    private readonly IMediator _mediator;

    public GetManagedBookingAvailabilityQueryHandler(
        IBookingManagementGrantRepository grants,
        IGuestSecretProtector secrets,
        IAuditEventWriter audit,
        IMediator mediator)
    {
        _grants = grants;
        _secrets = secrets;
        _audit = audit;
        _mediator = mediator;
    }

    public async Task<OperationResult<List<AvailableTimeSlotDTO>>> Handle(
        GetManagedBookingAvailabilityQuery request,
        CancellationToken cancellationToken)
    {
        var access = await GuestBookingAccess.ResolveAsync(
            request.Token, _grants, _secrets, _audit, cancellationToken);
        if (access is null)
        {
            return OperationResult<List<AvailableTimeSlotDTO>>.Failure(
                GuestBookingAccess.DeniedMessage, OperationFailureType.NotFound);
        }

        var booking = access.Value.Booking;
        if (string.IsNullOrWhiteSpace(booking.EmployeeId))
        {
            return OperationResult<List<AvailableTimeSlotDTO>>.Success([]);
        }

        // Samma tillgänglighetsberäkning som det publika bokningsflödet använder.
        var slots = await _mediator.Send(
            new GetAvailableTimeSlotsQuery(booking.ServiceId, booking.EmployeeId, request.Date),
            cancellationToken);

        return OperationResult<List<AvailableTimeSlotDTO>>.Success(slots);
    }
}
