using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using MediatR;
using Microsoft.Extensions.Configuration;

namespace Application_Layer.Queries.GuestBookingQueries.GetManagedBookingCalendar;

public sealed class GetManagedBookingCalendarQueryHandler
    : IRequestHandler<GetManagedBookingCalendarQuery, OperationResult<CalendarFile>>
{
    private readonly IBookingManagementGrantRepository _grants;
    private readonly IServiceRepository _services;
    private readonly ILocationStaffRepository _staff;
    private readonly IGuestSecretProtector _secrets;
    private readonly IAuditEventWriter _audit;
    private readonly IConfiguration _configuration;

    public GetManagedBookingCalendarQueryHandler(
        IBookingManagementGrantRepository grants,
        IServiceRepository services,
        ILocationStaffRepository staff,
        IGuestSecretProtector secrets,
        IAuditEventWriter audit,
        IConfiguration configuration)
    {
        _grants = grants;
        _services = services;
        _staff = staff;
        _secrets = secrets;
        _audit = audit;
        _configuration = configuration;
    }

    public async Task<OperationResult<CalendarFile>> Handle(
        GetManagedBookingCalendarQuery request,
        CancellationToken cancellationToken)
    {
        var access = await GuestBookingAccess.ResolveAsync(
            request.Token, _grants, _secrets, _audit, cancellationToken);
        if (access is null)
        {
            return OperationResult<CalendarFile>.Failure(
                GuestBookingAccess.DeniedMessage, OperationFailureType.NotFound);
        }

        var booking = access.Value.Booking;
        var service = await _services.GetServiceByIdAsync(booking.ServiceId);
        var employees = await _staff.GetActiveEmployeesAsync();
        var employee = employees.FirstOrDefault(candidate => candidate.Id == booking.EmployeeId);

        var content = CalendarInvite.Build(
            booking,
            service?.Name ?? booking.Service?.Name ?? "Behandling",
            employee is null ? null : $"{employee.FirstName} {employee.LastName}".Trim(),
            _configuration["Notifications:BrandName"] ?? "Elsa Beauty",
            locationDescription: null);

        return OperationResult<CalendarFile>.Success(
            new CalendarFile(CalendarInvite.FileName(booking), content));
    }
}
