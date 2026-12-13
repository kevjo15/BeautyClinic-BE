using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.GuestBookingCommands.RescheduleManagedBooking;

/// <summary>
/// ADR 0022. Samma gräns som avbokning: en aktiv bokning vars tid inte har
/// börjat. Servern prövar om medarbetare, eligibility, arbetstid och krock för
/// den nya tiden och behåller den gamla om något av det brister.
/// </summary>
public sealed class RescheduleManagedBookingCommandHandler
    : IRequestHandler<RescheduleManagedBookingCommand, OperationResult<GuestBookingDTO>>
{
    private readonly IBookingMutationLock _mutationLock;
    private readonly IBookingManagementGrantRepository _grants;
    private readonly IBookingRepository _bookings;
    private readonly IServiceRepository _services;
    private readonly ILocationStaffRepository _staff;
    private readonly IEmployeeServiceEligibilityRepository _eligibility;
    private readonly IWorkingTimeService _workingTime;
    private readonly IGuestSecretProtector _secrets;
    private readonly IAuditEventWriter _audit;
    private readonly IApplicationTransactionManager _transactions;

    public RescheduleManagedBookingCommandHandler(
        IBookingManagementGrantRepository grants,
        IBookingRepository bookings,
        IServiceRepository services,
        ILocationStaffRepository staff,
        IEmployeeServiceEligibilityRepository eligibility,
        IWorkingTimeService workingTime,
        IGuestSecretProtector secrets,
        IAuditEventWriter audit,
        IApplicationTransactionManager transactions, IBookingMutationLock mutationLock)
    {
        _mutationLock = mutationLock;
        _grants = grants;
        _bookings = bookings;
        _services = services;
        _staff = staff;
        _eligibility = eligibility;
        _workingTime = workingTime;
        _secrets = secrets;
        _audit = audit;
        _transactions = transactions;
    }

    public async Task<OperationResult<GuestBookingDTO>> Handle(
        RescheduleManagedBookingCommand request,
        CancellationToken cancellationToken)
    {

        var access = await GuestBookingAccess.ResolveAsync(
            request.Token, _grants, _secrets, _audit, cancellationToken);
        if (access is null)
        {
            return Failure(GuestBookingAccess.DeniedMessage, OperationFailureType.NotFound);
        }

        await using var bookingLease = await _mutationLock.AcquireAsync(access.Value.Booking.Id, cancellationToken);
        await using var transaction = await _transactions.BeginAsync(ApplicationTransactionIsolation.Serializable, cancellationToken);
        access = await GuestBookingAccess.ResolveAsync(request.Token, _grants, _secrets, _audit, cancellationToken);
        if (access is null)
            return OperationResult<GuestBookingDTO>.Failure(GuestBookingAccess.DeniedMessage, OperationFailureType.NotFound);

        var booking = access.Value.Booking;
        if (!GuestBookingProjection.CanCancel(booking))
        {
            return Failure(
                "Den här tiden går inte längre att ändra. Kontakta kliniken.",
                OperationFailureType.Validation);
        }

        // Gästbokningar bär ingen onlinebetalning i denna version. Skulle en
        // betald bokning nå hit ska kliniken hantera den, inte servern tyst.
        if (booking.PaymentStatus == PaymentStatus.PaidInFull)
        {
            return Failure(
                "Kontakta kliniken för att ändra den här tiden.",
                OperationFailureType.Validation);
        }

        var service = await _services.GetServiceByIdAsync(booking.ServiceId);
        if (service is null || service.Duration <= TimeSpan.Zero)
        {
            return Failure("Behandlingen kunde inte hittas.", OperationFailureType.NotFound);
        }

        if (string.IsNullOrWhiteSpace(booking.EmployeeId) ||
            !await _staff.IsActiveEmployeeAsync(booking.EmployeeId) ||
            !await _eligibility.IsEligibleAsync(booking.EmployeeId, service.Id))
        {
            return Failure(
                "Tiden går inte att flytta just nu. Kontakta kliniken.",
                OperationFailureType.Conflict);
        }

        var startTime = DateTime.SpecifyKind(request.StartTime, DateTimeKind.Unspecified);
        var endTime = startTime.Add(service.Duration);
        var now = SwedishTime.Now;
        if (startTime <= now || startTime > now.AddYears(1) ||
            DateOnly.FromDateTime(startTime) != DateOnly.FromDateTime(endTime) ||
            !await _workingTime.IsWithinWorkingTimeAsync(booking.EmployeeId, startTime, endTime))
        {
            return Failure(UnavailableMessage, OperationFailureType.Conflict);
        }


        // Den egna bokningen räknas inte som krock — den är ju den som flyttas.
        if (await _bookings.HasConflictAsync(booking.Id, booking.EmployeeId, startTime, endTime))
        {
            await transaction.RollbackAsync(cancellationToken);
            return Failure(UnavailableMessage, OperationFailureType.Conflict);
        }

        booking.StartTime = startTime;
        booking.EndTime = endTime;

        // En flyttad tid ska påminnas på nytt.
        booking.ReminderSentAt = null;

        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.BookingUpdated,
            AuditTargetTypes.Booking,
            booking.Id.ToString(),
            AuditOutcome.Success,
            IncludeLocation: true));
        await _bookings.UpdateAsync(booking);
        await transaction.CommitAsync(cancellationToken);

        var employees = await _staff.GetActiveEmployeesAsync();
        var employee = employees.FirstOrDefault(candidate => candidate.Id == booking.EmployeeId);

        return OperationResult<GuestBookingDTO>.Success(
            GuestBookingProjection.ToGuestBookingDto(
                booking,
                service.Name,
                service.Price,
                employee is null ? null : $"{employee.FirstName} {employee.LastName}".Trim()));
    }

    private const string UnavailableMessage =
        "Tiden är inte tillgänglig. Välj en annan tid — din nuvarande tid är kvar tills du valt en ny.";

    private static OperationResult<GuestBookingDTO> Failure(
        string message,
        OperationFailureType failureType) =>
        OperationResult<GuestBookingDTO>.Failure(message, failureType);
}
