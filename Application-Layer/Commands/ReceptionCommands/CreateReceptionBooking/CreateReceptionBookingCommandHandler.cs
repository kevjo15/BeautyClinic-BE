using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.ReceptionCommands.CreateReceptionBooking;

public sealed class CreateReceptionBookingCommandHandler
    : IRequestHandler<CreateReceptionBookingCommand, OperationResult<BookingDTO>>
{
    private readonly IBookingAuthorizationService _authorization;
    private readonly ICustomerRecordRepository _customers;
    private readonly IServiceRepository _services;
    private readonly ILocationStaffRepository _staff;
    private readonly IEmployeeServiceEligibilityRepository _eligibility;
    private readonly IWorkingTimeService _workingTime;
    private readonly IBookingRepository _bookings;
    private readonly IAuditEventWriter _audit;
    private readonly IApplicationTransactionManager _transactions;
    private readonly IApplicationMapper _mapper;

    public CreateReceptionBookingCommandHandler(
        IBookingAuthorizationService authorization,
        ICustomerRecordRepository customers,
        IServiceRepository services,
        ILocationStaffRepository staff,
        IEmployeeServiceEligibilityRepository eligibility,
        IWorkingTimeService workingTime,
        IBookingRepository bookings,
        IAuditEventWriter audit,
        IApplicationTransactionManager transactions,
        IApplicationMapper mapper)
    {
        _authorization = authorization;
        _customers = customers;
        _services = services;
        _staff = staff;
        _eligibility = eligibility;
        _workingTime = workingTime;
        _bookings = bookings;
        _audit = audit;
        _transactions = transactions;
        _mapper = mapper;
    }

    public async Task<OperationResult<BookingDTO>> Handle(
        CreateReceptionBookingCommand request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanOperateReception();
        if (request.Source is not (BookingSource.StaffAssisted or BookingSource.WalkIn))
        {
            return OperationResult<BookingDTO>.Failure(
                "Okänd bokningskälla.", OperationFailureType.Validation);
        }

        var customer = await _customers.GetByIdAsync(request.CustomerRecordId);
        if (customer is null)
        {
            return OperationResult<BookingDTO>.Failure(
                "Kunden kunde inte hittas.", OperationFailureType.NotFound);
        }

        var service = await _services.GetServiceByIdAsync(request.ServiceId);
        if (service is null)
        {
            return OperationResult<BookingDTO>.Failure(
                "Behandlingen kunde inte hittas.", OperationFailureType.NotFound);
        }

        if (string.IsNullOrWhiteSpace(request.EmployeeId) ||
            !await _staff.IsActiveEmployeeAsync(request.EmployeeId) ||
            !await _eligibility.IsEligibleAsync(request.EmployeeId, service.Id))
        {
            return OperationResult<BookingDTO>.Failure(
                "Medarbetaren kunde inte hittas för behandlingen.",
                OperationFailureType.NotFound);
        }

        var now = SwedishTime.Now;
        var startTime = DateTime.SpecifyKind(request.StartTime, DateTimeKind.Unspecified);
        var earliest = request.Source == BookingSource.WalkIn
            ? now.AddMinutes(-15)
            : now;
        if (startTime <= earliest || startTime > now.AddYears(1))
        {
            return OperationResult<BookingDTO>.Failure(
                "Välj en giltig kommande tid.",
                OperationFailureType.Validation);
        }

        var endTime = startTime.Add(service.Duration);
        if (service.Duration <= TimeSpan.Zero ||
            DateOnly.FromDateTime(startTime) != DateOnly.FromDateTime(endTime) ||
            !await _workingTime.IsWithinWorkingTimeAsync(request.EmployeeId, startTime, endTime))
        {
            return OperationResult<BookingDTO>.Failure(
                "Tiden är inte tillgänglig för medarbetaren.",
                OperationFailureType.Conflict);
        }

        var booking = new BookingModel
        {
            Id = Guid.NewGuid(),
            CustomerRecordId = customer.Id,
            CustomerRecord = customer,
            ServiceId = service.Id,
            Service = service,
            EmployeeId = request.EmployeeId,
            StartTime = startTime,
            EndTime = endTime,
            Source = request.Source,
            Status = BookingStatus.Active,
            PaymentStatus = PaymentStatus.None,
            AmountPaid = 0
        };

        await using var transaction = await _transactions.BeginAsync(
            ApplicationTransactionIsolation.Serializable, cancellationToken);
        if (!await _staff.IsActiveEmployeeAsync(request.EmployeeId) ||
            !await _eligibility.IsEligibleAsync(request.EmployeeId, service.Id) ||
            !await _workingTime.IsWithinWorkingTimeAsync(request.EmployeeId, startTime, endTime))
            return OperationResult<BookingDTO>.Failure("Tiden är inte längre tillgänglig. Välj en annan tid.", OperationFailureType.Conflict);

        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.BookingCreated,
            AuditTargetTypes.Booking,
            booking.Id.ToString(),
            AuditOutcome.Success,
            AuditMetadata.StaffBooking(request.Source.ToString()),
            IncludeLocation: true));

        if (!await _bookings.TryAddIfNoConflictAsync(booking))
        {
            await transaction.RollbackAsync(cancellationToken);
            _audit.DiscardStaged();
            return OperationResult<BookingDTO>.Failure(
                "Tiden är inte längre tillgänglig. Välj en annan tid.",
                OperationFailureType.Conflict);
        }

        await transaction.CommitAsync(cancellationToken);
        return OperationResult<BookingDTO>.Success(_mapper.ToBookingDto(booking));
    }
}
