using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Commands.GuestBookingCommands.StartGuestBookingSession;

/// <summary>
/// ADR 0022 steg 1–2. Kontrollerar samma serverägda regler som en vanlig
/// bokning, men <em>reserverar ingenting</em>: tiden kan tas av någon annan
/// medan koden är på väg, och slutsteget kontrollerar därför allt igen.
/// </summary>
public sealed class StartGuestBookingSessionCommandHandler
    : IRequestHandler<StartGuestBookingSessionCommand, OperationResult<GuestBookingSessionDTO>>
{
    private readonly IServiceRepository _services;
    private readonly ILocationStaffRepository _staff;
    private readonly IEmployeeServiceEligibilityRepository _eligibility;
    private readonly IWorkingTimeService _workingTime;
    private readonly IGuestBookingSessionRepository _sessions;
    private readonly IGuestSecretProtector _secrets;
    private readonly IGuestBookingEmailService _email;
    private readonly IAuditEventWriter _audit;
    private readonly ILogger<StartGuestBookingSessionCommandHandler> _logger;

    public StartGuestBookingSessionCommandHandler(
        IServiceRepository services,
        ILocationStaffRepository staff,
        IEmployeeServiceEligibilityRepository eligibility,
        IWorkingTimeService workingTime,
        IGuestBookingSessionRepository sessions,
        IGuestSecretProtector secrets,
        IGuestBookingEmailService email,
        IAuditEventWriter audit,
        ILogger<StartGuestBookingSessionCommandHandler> logger)
    {
        _services = services;
        _staff = staff;
        _eligibility = eligibility;
        _workingTime = workingTime;
        _sessions = sessions;
        _secrets = secrets;
        _email = email;
        _audit = audit;
        _logger = logger;
    }

    public async Task<OperationResult<GuestBookingSessionDTO>> Handle(
        StartGuestBookingSessionCommand request,
        CancellationToken cancellationToken)
    {
        var firstName = CustomerContact.NullIfBlank(request.Contact.FirstName);
        var lastName = CustomerContact.NullIfBlank(request.Contact.LastName);
        var email = CustomerContact.NullIfBlank(request.Contact.Email);
        var phone = CustomerContact.NullIfBlank(request.Contact.PhoneNumber);

        if (!CustomerContact.IsValidName(firstName) || !CustomerContact.IsValidName(lastName))
        {
            return Invalid("Ange förnamn och efternamn, högst 100 tecken vardera.");
        }
        if (email is null || !CustomerContact.IsValidEmail(email))
        {
            return Invalid("Ange en giltig e-postadress.");
        }

        // Ägarbeslut 2026-07-25: numret krävs för att kliniken ska kunna nå
        // kunden samma dag. Det verifieras däremot inte — bara e-posten bevisas,
        // så numret får aldrig behandlas som en bekräftad identitet.
        var normalizedPhone = CustomerContact.NormalizePhone(phone);
        if (phone is null || phone.Length > CustomerContact.MaxPhoneLength || normalizedPhone is null)
        {
            return Invalid("Ange ett giltigt mobilnummer.");
        }

        var service = await _services.GetServiceByIdAsync(request.ServiceId);
        if (service is null)
        {
            return OperationResult<GuestBookingSessionDTO>.Failure(
                "Behandlingen kunde inte hittas.", OperationFailureType.NotFound);
        }

        // Samma svar som för okänd medarbetare — saknad eligibility får inte gå
        // att skilja från att personen inte finns (ADR 0012).
        if (string.IsNullOrWhiteSpace(request.EmployeeId) ||
            !await _staff.IsActiveEmployeeAsync(request.EmployeeId) ||
            !await _eligibility.IsEligibleAsync(request.EmployeeId, service.Id))
        {
            return OperationResult<GuestBookingSessionDTO>.Failure(
                "Medarbetaren kunde inte hittas för behandlingen.",
                OperationFailureType.NotFound);
        }

        var startTime = DateTime.SpecifyKind(request.StartTime, DateTimeKind.Unspecified);
        var now = SwedishTime.Now;
        if (startTime <= now || startTime > now.AddYears(1))
        {
            return Invalid("Välj en giltig kommande tid.");
        }

        var endTime = startTime.Add(service.Duration);
        if (service.Duration <= TimeSpan.Zero ||
            DateOnly.FromDateTime(startTime) != DateOnly.FromDateTime(endTime) ||
            !await _workingTime.IsWithinWorkingTimeAsync(request.EmployeeId, startTime, endTime))
        {
            return OperationResult<GuestBookingSessionDTO>.Failure(
                "Tiden är inte tillgänglig. Välj en annan tid.",
                OperationFailureType.Conflict);
        }

        var code = _secrets.CreateVerificationCode();
        var nowUtc = DateTime.UtcNow;
        var session = new GuestBookingSessionModel
        {
            Id = Guid.NewGuid(),
            ServiceId = service.Id,
            EmployeeId = request.EmployeeId,
            StartTime = startTime,
            EndTime = endTime,
            FirstName = firstName!,
            LastName = lastName!,
            Email = email,
            NormalizedEmail = CustomerContact.NormalizeEmail(email),
            PhoneNumber = phone,
            NormalizedPhoneNumber = normalizedPhone,
            CodeHash = _secrets.Hash(code),
            CodeExpiresAtUtc = nowUtc.Add(GuestBookingPolicy.VerificationCodeLifetime),
            ExpiresAtUtc = nowUtc.Add(GuestBookingPolicy.SessionLifetime),
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc
        };

        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.GuestSessionStarted,
            AuditTargetTypes.GuestBookingSession,
            session.Id.ToString(),
            AuditOutcome.Success,
            AuditMetadata.GuestSession(service.Id, phone is not null),
            IncludeLocation: true));
        await _sessions.AddAsync(session);

        try
        {
            await _email.SendVerificationCodeAsync(
                session.Email,
                session.FirstName,
                code,
                GuestBookingPolicy.VerificationCodeLifetime,
                cancellationToken);
        }
        catch (Exception exception)
        {
            // Sessionen finns kvar men är oanvändbar utan koden. Var ärlig i stället
            // för att låta kunden vänta på ett mejl som aldrig kommer.
            _logger.LogError(exception,
                "Failed to send the guest verification code for session {SessionId}.",
                session.Id);
            return OperationResult<GuestBookingSessionDTO>.Failure(
                "Vi kunde inte skicka koden just nu. Försök igen om en liten stund.",
                OperationFailureType.ExternalDependency);
        }

        return OperationResult<GuestBookingSessionDTO>.Success(new GuestBookingSessionDTO
        {
            SessionId = session.Id,
            MaskedEmail = CustomerContact.MaskEmail(session.Email),
            CodeExpiresAtUtc = session.CodeExpiresAtUtc,
            SessionExpiresAtUtc = session.ExpiresAtUtc,
            AttemptsRemaining = GuestBookingPolicy.MaxVerificationAttempts
        });
    }

    private static OperationResult<GuestBookingSessionDTO> Invalid(string message) =>
        OperationResult<GuestBookingSessionDTO>.Failure(message, OperationFailureType.Validation);
}
