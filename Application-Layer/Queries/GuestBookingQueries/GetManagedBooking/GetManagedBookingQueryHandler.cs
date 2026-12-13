using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Queries.GuestBookingQueries.GetManagedBooking;

public sealed class GetManagedBookingQueryHandler
    : IRequestHandler<GetManagedBookingQuery, OperationResult<GuestBookingDTO>>
{
    private readonly IBookingManagementGrantRepository _grants;
    private readonly IServiceRepository _services;
    private readonly ILocationStaffRepository _staff;
    private readonly IGuestSecretProtector _secrets;
    private readonly IAuditEventWriter _audit;

    public GetManagedBookingQueryHandler(
        IBookingManagementGrantRepository grants,
        IServiceRepository services,
        ILocationStaffRepository staff,
        IGuestSecretProtector secrets,
        IAuditEventWriter audit)
    {
        _grants = grants;
        _services = services;
        _staff = staff;
        _secrets = secrets;
        _audit = audit;
    }

    public async Task<OperationResult<GuestBookingDTO>> Handle(
        GetManagedBookingQuery request,
        CancellationToken cancellationToken)
    {
        var access = await GuestBookingAccess.ResolveAsync(
            request.Token, _grants, _secrets, _audit, cancellationToken);
        if (access is null)
        {
            return OperationResult<GuestBookingDTO>.Failure(
                GuestBookingAccess.DeniedMessage, OperationFailureType.NotFound);
        }

        var booking = access.Value.Booking;
        var service = await _services.GetServiceByIdAsync(booking.ServiceId);
        var employees = await _staff.GetActiveEmployeesAsync();
        var employee = employees.FirstOrDefault(candidate => candidate.Id == booking.EmployeeId);

        return OperationResult<GuestBookingDTO>.Success(
            GuestBookingProjection.ToGuestBookingDto(
                booking,
                service?.Name ?? booking.Service?.Name ?? string.Empty,
                service?.Price ?? 0,
                employee is null ? null : $"{employee.FirstName} {employee.LastName}".Trim()));
    }
}
