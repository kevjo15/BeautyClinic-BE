using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Commands.GuestBookingCommands.CreateGuestBooking;

/// <summary>
/// ADR 0022 steg 4–6. Verifieringen har inte hållit tiden, så varje serverägd
/// regel prövas om här: tjänst, medarbetare, eligibility, arbetstid och krock.
/// Kundposten återanvänds bara vid en entydig träff inom organisationen.
/// </summary>
public sealed class CreateGuestBookingCommandHandler
    : IRequestHandler<CreateGuestBookingCommand, OperationResult<GuestBookingCreatedDTO>>
{
    private readonly IGuestBookingSessionRepository _sessions;
    private readonly ICustomerRecordRepository _customers;
    private readonly IServiceRepository _services;
    private readonly ILocationStaffRepository _staff;
    private readonly IEmployeeServiceEligibilityRepository _eligibility;
    private readonly IWorkingTimeService _workingTime;
    private readonly IBookingRepository _bookings;
    private readonly IBookingManagementGrantRepository _grants;
    private readonly IGuestSecretProtector _secrets;
    private readonly IGuestBookingEmailService _email;
    private readonly INotificationOutboxRepository _outbox;
    private readonly IAuditEventWriter _audit;
    private readonly IApplicationTransactionManager _transactions;
    private readonly ILogger<CreateGuestBookingCommandHandler> _logger;

    public CreateGuestBookingCommandHandler(
        IGuestBookingSessionRepository sessions,
        ICustomerRecordRepository customers,
        IServiceRepository services,
        ILocationStaffRepository staff,
        IEmployeeServiceEligibilityRepository eligibility,
        IWorkingTimeService workingTime,
        IBookingRepository bookings,
        IBookingManagementGrantRepository grants,
        IGuestSecretProtector secrets,
        IGuestBookingEmailService email,
        INotificationOutboxRepository outbox,
        IAuditEventWriter audit,
        IApplicationTransactionManager transactions,
        ILogger<CreateGuestBookingCommandHandler> logger)
    {
        _sessions = sessions;
        _customers = customers;
        _services = services;
        _staff = staff;
        _eligibility = eligibility;
        _workingTime = workingTime;
        _bookings = bookings;
        _grants = grants;
        _secrets = secrets;
        _email = email;
        _outbox = outbox;
        _audit = audit;
        _transactions = transactions;
        _logger = logger;
    }

    public async Task<OperationResult<GuestBookingCreatedDTO>> Handle(
        CreateGuestBookingCommand request,
        CancellationToken cancellationToken)
    {
        var session = await _sessions.GetByIdAsync(request.SessionId);
        if (session is null)
        {
            return Failure("Bokningen kunde inte slutföras. Börja om.", OperationFailureType.NotFound);
        }

        var service = await _services.GetServiceByIdAsync(session.ServiceId);
        if (service is null)
        {
            return Failure("Behandlingen kunde inte hittas.", OperationFailureType.NotFound);
        }

        // Dubbelklick eller nätverksomförsök får inte skapa en andra bokning.
        if (session.ConsumedAtUtc is not null)
        {
            var existing = session.CreatedBookingId is null
                ? null
                : await _bookings.GetByIdAsync(session.CreatedBookingId.Value);
            return existing is null
                ? Failure("Bokningen kunde inte slutföras. Börja om.", OperationFailureType.Validation)
                : Created(
                    existing,
                    service,
                    await ResolveEmployeeNameAsync(session.EmployeeId),
                    managementLinkSent: true);
        }

        var nowUtc = DateTime.UtcNow;
        if (session.VerifiedAtUtc is null)
        {
            return Failure("Bekräfta din e-postadress först.", OperationFailureType.Validation);
        }
        if (session.ExpiresAtUtc <= nowUtc)
        {
            return Failure(
                "Tiden för att slutföra bokningen har gått ut. Börja om.",
                OperationFailureType.Validation);
        }

        if (!await _staff.IsActiveEmployeeAsync(session.EmployeeId) ||
            !await _eligibility.IsEligibleAsync(session.EmployeeId, service.Id))
        {
            return Failure(
                "Medarbetaren kunde inte hittas för behandlingen.",
                OperationFailureType.NotFound);
        }

        // Priset och varaktigheten läses om från tjänsten: sessionen får inte
        // låsa ett gammalt pris om kliniken hunnit ändra det.
        var startTime = session.StartTime;
        var endTime = startTime.Add(service.Duration);
        if (startTime <= SwedishTime.Now ||
            service.Duration <= TimeSpan.Zero ||
            DateOnly.FromDateTime(startTime) != DateOnly.FromDateTime(endTime) ||
            !await _workingTime.IsWithinWorkingTimeAsync(session.EmployeeId, startTime, endTime))
        {
            return Failure(
                "Tiden är inte längre tillgänglig. Välj en annan tid.",
                OperationFailureType.Conflict);
        }

        var matches = await _customers.FindActiveByNormalizedEmailAsync(session.NormalizedEmail, 2);
        var reusedCustomer = matches.Count == 1 ? matches[0] : null;
        var ambiguousMatch = matches.Count > 1;

        var customer = reusedCustomer ?? new CustomerRecordModel
        {
            Id = Guid.NewGuid(),
            FirstName = session.FirstName,
            LastName = session.LastName,
            Email = session.Email,
            NormalizedEmail = session.NormalizedEmail,
            PhoneNumber = session.PhoneNumber,
            NormalizedPhoneNumber = session.NormalizedPhoneNumber,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc
        };

        var booking = new BookingModel
        {
            Id = Guid.NewGuid(),
            CustomerRecordId = customer.Id,
            CustomerRecord = customer,
            ServiceId = service.Id,
            Service = service,
            EmployeeId = session.EmployeeId,
            StartTime = startTime,
            EndTime = endTime,
            Source = BookingSource.GuestOnline,
            Status = BookingStatus.Active,
            PaymentStatus = PaymentStatus.None,
            AmountPaid = 0
        };

        var managementToken = _secrets.CreateManagementToken();
        var grant = new BookingManagementGrantModel
        {
            Id = Guid.NewGuid(),
            BookingId = booking.Id,
            TokenHash = _secrets.Hash(managementToken),
            ExpiresAtUtc = SwedishTime.ToUtc(endTime)
                .Add(GuestBookingPolicy.ManagementGrantLifetimeAfterVisit),
            CreatedAtUtc = nowUtc
        };

        session.ConsumedAtUtc = nowUtc;
        session.CreatedBookingId = booking.Id;
        session.UpdatedAtUtc = nowUtc;

        await using var transaction = await _transactions.BeginAsync(
            ApplicationTransactionIsolation.Serializable, cancellationToken);

        if (!await _staff.IsActiveEmployeeAsync(session.EmployeeId) ||
            !await _eligibility.IsEligibleAsync(session.EmployeeId, service.Id) ||
            !await _workingTime.IsWithinWorkingTimeAsync(session.EmployeeId, startTime, endTime))
            return OperationResult<GuestBookingCreatedDTO>.Failure("Tiden är inte längre tillgänglig. Välj en annan tid.", OperationFailureType.Conflict);

        if (reusedCustomer is null)
        {
            _customers.Stage(customer);
            _audit.StageMandatory(new AuditEventDraft(
                AuditActions.CustomerRecordCreated,
                AuditTargetTypes.CustomerRecord,
                customer.Id.ToString(),
                AuditOutcome.Success,
                IncludeLocation: true));
        }

        _grants.Stage(grant);
        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.BookingManagementGrantIssued,
            AuditTargetTypes.BookingManagementGrant,
            grant.Id.ToString(),
            AuditOutcome.Success,
            IncludeLocation: true));
        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.BookingCreated,
            AuditTargetTypes.Booking,
            booking.Id.ToString(),
            AuditOutcome.Success,
            AuditMetadata.GuestBooking(reusedCustomer is not null, ambiguousMatch),
            IncludeLocation: true));

        if (!await _bookings.TryAddIfNoConflictAsync(booking))
        {
            await transaction.RollbackAsync(cancellationToken);
            _audit.DiscardStaged();
            return Failure(
                "Tiden är inte längre tillgänglig. Välj en annan tid.",
                OperationFailureType.Conflict);
        }

        _outbox.StageForBooking(OutboxMessageKind.GuestBookingConfirmation, booking, nowUtc, CriticalNotificationQueue.FastPathGracePeriod);
        await _sessions.UpdateAsync(session);
        await transaction.CommitAsync(cancellationToken);

        // Bokningen är bekräftad. Ett misslyckat mejl får inte ta bort den —
        // kunden får i stället veta att länken inte kunde skickas.
        var employeeName = await ResolveEmployeeNameAsync(session.EmployeeId);
        var managementLinkSent = true;
        try
        {
            await _email.SendBookingConfirmationAsync(
                new GuestBookingConfirmationEmail(
                    session.Email,
                    session.FirstName,
                    service.Name,
                    employeeName,
                    booking.StartTime,
                    service.Price,
                    managementToken),
                cancellationToken);
            await _outbox.MarkSentForBookingAsync(OutboxMessageKind.GuestBookingConfirmation, booking, DateTime.UtcNow, cancellationToken);
        }
        catch (Exception exception)
        {
            managementLinkSent = false;
            _logger.LogError(exception,
                "Failed to send the guest booking confirmation for booking {BookingId}.",
                booking.Id);

            // Kunden är bokad men saknar sin länk. Kön gör om utskicket, och
            // präglar då en ny länk — den här är förlorad med mejlet.
            // The original durable row remains pending; never create a second retry row.
        }

        return Created(booking, service, employeeName, managementLinkSent);
    }

    private async Task<string?> ResolveEmployeeNameAsync(string employeeId)
    {
        var employees = await _staff.GetActiveEmployeesAsync();
        var employee = employees.FirstOrDefault(candidate => candidate.Id == employeeId);
        return employee is null
            ? null
            : $"{employee.FirstName} {employee.LastName}".Trim();
    }

    private static OperationResult<GuestBookingCreatedDTO> Created(
        BookingModel booking,
        ServiceModel service,
        string? employeeName,
        bool managementLinkSent) =>
        OperationResult<GuestBookingCreatedDTO>.Success(new GuestBookingCreatedDTO
        {
            Booking = GuestBookingProjection.ToGuestBookingDto(
                booking, service.Name, service.Price, employeeName),
            ManagementLinkSent = managementLinkSent
        });

    private static OperationResult<GuestBookingCreatedDTO> Failure(
        string message,
        OperationFailureType failureType) =>
        OperationResult<GuestBookingCreatedDTO>.Failure(message, failureType);
}
