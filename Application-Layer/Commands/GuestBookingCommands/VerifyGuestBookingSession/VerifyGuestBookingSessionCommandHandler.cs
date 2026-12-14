using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.GuestBookingCommands.VerifyGuestBookingSession;

public sealed class VerifyGuestBookingSessionCommandHandler
    : IRequestHandler<VerifyGuestBookingSessionCommand, OperationResult<GuestVerificationResultDTO>>
{
    private const string ExpiredMessage =
        "Koden har gått ut. Begär en ny kod och försök igen.";

    private readonly IGuestBookingSessionRepository _sessions;
    private readonly IGuestSecretProtector _secrets;
    private readonly IAuditEventWriter _audit;

    public VerifyGuestBookingSessionCommandHandler(
        IGuestBookingSessionRepository sessions,
        IGuestSecretProtector secrets,
        IAuditEventWriter audit)
    {
        _sessions = sessions;
        _secrets = secrets;
        _audit = audit;
    }

    public async Task<OperationResult<GuestVerificationResultDTO>> Handle(
        VerifyGuestBookingSessionCommand request,
        CancellationToken cancellationToken)
    {
        var session = await _sessions.GetByIdAsync(request.SessionId);

        // Okänd session och förbrukad session ger samma svar: ett giltigt
        // sessions-ID ska inte gå att skilja från ett påhittat.
        if (session is null || session.ConsumedAtUtc is not null)
        {
            return Failure("Koden stämmer inte eller har gått ut.");
        }

        var nowUtc = DateTime.UtcNow;
        if (session.ExpiresAtUtc <= nowUtc)
        {
            return Failure(ExpiredMessage);
        }

        // Redan verifierad: svara idempotent i stället för att bränna ett försök
        // om kunden råkar skicka koden två gånger.
        if (session.VerifiedAtUtc is not null)
        {
            return Success(session);
        }

        if (session.AttemptCount >= GuestBookingPolicy.MaxVerificationAttempts)
        {
            return Failure("För många försök. Begär en ny kod.");
        }

        var code = (request.Code ?? string.Empty).Trim();
        if (session.CodeExpiresAtUtc <= nowUtc || !_secrets.Matches(code, session.CodeHash))
        {
            session.AttemptCount++;
            session.UpdatedAtUtc = nowUtc;
            var locked = session.AttemptCount >= GuestBookingPolicy.MaxVerificationAttempts;

            _audit.StageMandatory(new AuditEventDraft(
                AuditActions.GuestVerificationFailed,
                AuditTargetTypes.GuestBookingSession,
                session.Id.ToString(),
                AuditOutcome.Denied,
                AuditMetadata.GuestVerification(session.AttemptCount, locked),
                IncludeLocation: true));
            await _sessions.UpdateAsync(session);

            if (session.CodeExpiresAtUtc <= nowUtc)
            {
                return Failure(ExpiredMessage);
            }

            return locked
                ? Failure("För många försök. Begär en ny kod.")
                : Failure("Koden stämmer inte. Kontrollera mejlet och försök igen.");
        }

        session.VerifiedAtUtc = nowUtc;
        session.UpdatedAtUtc = nowUtc;
        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.GuestSessionVerified,
            AuditTargetTypes.GuestBookingSession,
            session.Id.ToString(),
            AuditOutcome.Success,
            AuditMetadata.GuestVerification(session.AttemptCount, false),
            IncludeLocation: true));
        await _sessions.UpdateAsync(session);

        return Success(session);
    }

    private static OperationResult<GuestVerificationResultDTO> Success(GuestBookingSessionModel session) =>
        OperationResult<GuestVerificationResultDTO>.Success(new GuestVerificationResultDTO
        {
            SessionId = session.Id,
            SessionExpiresAtUtc = session.ExpiresAtUtc
        });

    private static OperationResult<GuestVerificationResultDTO> Failure(string message) =>
        OperationResult<GuestVerificationResultDTO>.Failure(message, OperationFailureType.Validation);
}
