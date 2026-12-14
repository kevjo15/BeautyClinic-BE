using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Commands.GuestBookingCommands.ResendManagementLinks;

/// <summary>
/// ADR 0022: hanteringstoken lämnar servern bara i mejlet, så en gäst som
/// förlorat mejlet har ingen väg tillbaka till sin bokning. Den här vägen
/// utfärdar nya grants för adressens kommande gästbokningar och mejlar dem.
///
/// <para>Att skicka en ny länk till samma adress försvagar ingenting: adressen
/// bevisades redan med engångskoden när bokningen skapades, och den nya länken
/// ger exakt samma åtkomst som den gamla — till samma bokning, inget annat.</para>
///
/// <para>Befintliga grants återkallas inte. En kund som råkar hitta det gamla
/// mejlet ska inte mötas av en död länk, och båda länkarna pekar ändå på samma
/// bokning med samma utgång.</para>
/// </summary>
public sealed class ResendManagementLinksCommandHandler
    : IRequestHandler<ResendManagementLinksCommand, OperationResult<Unit>>
{
    private readonly IBookingRepository _bookings;
    private readonly IBookingManagementGrantRepository _grants;
    private readonly ICustomerRecordRepository _customers;
    private readonly IGuestSecretProtector _secrets;
    private readonly IGuestBookingEmailService _email;
    private readonly INotificationOutboxRepository _outbox;
    private readonly ILogger<ResendManagementLinksCommandHandler> _logger;

    public ResendManagementLinksCommandHandler(
        IBookingRepository bookings,
        IBookingManagementGrantRepository grants,
        ICustomerRecordRepository customers,
        IGuestSecretProtector secrets,
        IGuestBookingEmailService email,
        INotificationOutboxRepository outbox,
        ILogger<ResendManagementLinksCommandHandler> logger)
    {
        _bookings = bookings;
        _grants = grants;
        _customers = customers;
        _secrets = secrets;
        _email = email;
        _outbox = outbox;
        _logger = logger;
    }

    public async Task<OperationResult<Unit>> Handle(
        ResendManagementLinksCommand request,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = CustomerContact.NormalizeEmail(request.Email.Trim());
        var nowUtc = DateTime.UtcNow;

        var bookings = await _bookings.GetUpcomingGuestBookingsByNormalizedEmailAsync(
            normalizedEmail, nowUtc);

        if (bookings.Count == 0)
        {
            // Samma svar som när något hittades. Skulle svaret skilja sig vore
            // endpointen ett sätt att ta reda på vem som är kund hos kliniken.
            return OperationResult<Unit>.Success(Unit.Value);
        }

        var records = await _customers.FindActiveByNormalizedEmailAsync(normalizedEmail, 1);
        var firstName = records.FirstOrDefault()?.FirstName ?? string.Empty;

        var links = new List<GuestManagementLink>(bookings.Count);
        foreach (var booking in bookings)
        {
            var token = _secrets.CreateManagementToken();

            _grants.StageForBooking(new BookingManagementGrantModel
            {
                Id = Guid.NewGuid(),
                BookingId = booking.Id,
                TokenHash = _secrets.Hash(token),
                ExpiresAtUtc = SwedishTime.ToUtc(booking.EndTime)
                    .Add(GuestBookingPolicy.ManagementGrantLifetimeAfterVisit),
                CreatedAtUtc = nowUtc,
            }, booking);
            _outbox.StageForBooking(OutboxMessageKind.GuestManagementLink, booking, nowUtc, CriticalNotificationQueue.FastPathGracePeriod);

            links.Add(new GuestManagementLink(
                booking.Service?.Name ?? string.Empty,
                booking.StartTime,
                token));
        }

        // Grants skrivs före utskicket. Ett mejl med en länk som inte hunnit
        // sparas vore värre än inget mejl alls. En SaveChanges är atomär, så
        // ingen omgivande transaktion behövs.
        await _grants.SaveStagedAsync(cancellationToken);

        try
        {
            await _email.SendManagementLinksAsync(
                new GuestManagementLinksEmail(request.Email.Trim(), firstName, links),
                cancellationToken);
            foreach (var booking in bookings)
                await _outbox.MarkSentForBookingAsync(OutboxMessageKind.GuestManagementLink, booking, DateTime.UtcNow, cancellationToken);
        }
        catch (Exception exception)
        {
            // Kunden får ändå det neutrala svaret. Att avslöja att utskicket
            // misslyckades skulle samtidigt avslöja att adressen har bokningar.
            _logger.LogError(exception,
                "Failed to resend guest management links for a booking request.");

            // Each pending outbox row was saved atomically with its grant.

        }

        return OperationResult<Unit>.Success(Unit.Value);
    }
}
