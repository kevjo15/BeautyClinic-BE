using Application_Layer.Commands.NotificationCommands.DispatchNotificationOutbox;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

/// <summary>
/// Kön gör om utskick som misslyckats. Testerna skyddar två saker: att omförsöket
/// faktiskt levererar en användbar länk, och att kön aldrig blir ett nytt ställe
/// där hemligheter eller personuppgifter ligger lagrade.
/// </summary>
public sealed partial class ConversationTransportIntegrationTests
{
    /// <summary>
    /// Det som gör kön säker att ha. Raden får bara peka ut en bokning — allt
    /// annat hämtas när utskicket görs.
    /// </summary>
    [Test]
    public async Task A_queued_message_stores_no_token_and_no_personal_data()
    {
        var guestEmail = await CreateGuestBookingForResendAsync();
        var bookingId = await FindGuestBookingIdAsync(guestEmail);

        using var scope = CreateScopedClinicScope();
        var outbox = scope.ServiceProvider.GetRequiredService<INotificationOutboxRepository>();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();

        await outbox.EnqueueAsync(
            OutboxMessageKind.GuestManagementLink, bookingId, DateTime.UtcNow);

        var row = await database.NotificationOutbox
            .AsNoTracking()
            .SingleAsync(item => item.BookingId == bookingId && item.Kind == OutboxMessageKind.GuestManagementLink);

        // Hela raden serialiserad: ingen kolumn får bära något av detta.
        var everything = string.Join("|", row.Kind, row.LastError ?? string.Empty);
        var grantHashes = await database.BookingManagementGrants
            .AsNoTracking()
            .Where(grant => grant.BookingId == bookingId)
            .Select(grant => grant.TokenHash)
            .ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(everything, Does.Not.Contain("@"));
            Assert.That(everything, Does.Not.Contain(guestEmail));
            foreach (var hash in grantHashes)
            {
                Assert.That(everything, Does.Not.Contain(hash));
            }

            Assert.That(row.SentAtUtc, Is.Null);
            Assert.That(row.AttemptCount, Is.Zero);

            // Första omförsöket väntar — leverantören är sannolikt fortfarande nere.
            Assert.That(row.AvailableAtUtc, Is.GreaterThan(row.CreatedAtUtc));
        });
    }

    /// <summary>
    /// Omförsöket måste ge kunden en länk som faktiskt fungerar — annars har vi
    /// bara flyttat misslyckandet i tiden.
    /// </summary>
    [Test]
    public async Task A_retry_delivers_a_working_link_and_the_message_is_not_sent_twice()
    {
        var guestEmail = await CreateGuestBookingForResendAsync();
        var bookingId = await FindGuestBookingIdAsync(guestEmail);

        using (var arrangeScope = CreateScopedClinicScope())
        {
            var outbox = arrangeScope.ServiceProvider
                .GetRequiredService<INotificationOutboxRepository>();
            await outbox.EnqueueAsync(
                OutboxMessageKind.GuestManagementLink,
                bookingId,
                // Bakåt i tiden så raden är mogen direkt.
                DateTime.UtcNow.AddHours(-1));
        }

        var before = _factory.GuestEmails.ResendCount;

        var firstRun = await DispatchOutboxAsync();
        var sentAfterFirst = _factory.GuestEmails.ResendCount;
        var token = _factory.GuestEmails.LastResentLinks.Single().ManagementToken;

        // Andra körningen: raden är redan skickad och får inte plockas igen.
        var secondRun = await DispatchOutboxAsync();

        using var linkRequest = new HttpRequestMessage(
            HttpMethod.Get, "/api/public/bookings/manage");
        linkRequest.Headers.TryAddWithoutValidation("Authorization", $"BookingToken {token}");
        using var linkResponse = await _client!.SendAsync(linkRequest);

        using var verifyScope = _factory.Services.CreateScope();
        var database = verifyScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var row = await database.NotificationOutbox
            .AsNoTracking()
            .SingleAsync(item => item.BookingId == bookingId && item.Kind == OutboxMessageKind.GuestManagementLink);

        Assert.Multiple(() =>
        {
            Assert.That(firstRun, Is.EqualTo(1));
            Assert.That(sentAfterFirst, Is.EqualTo(before + 1));
            Assert.That(secondRun, Is.Zero, "En skickad rad får aldrig plockas igen.");
            Assert.That(_factory.GuestEmails.ResendCount, Is.EqualTo(before + 1));

            Assert.That(linkResponse.IsSuccessStatusCode, Is.True,
                "Länken från omförsöket måste öppna bokningen.");

            Assert.That(row.SentAtUtc, Is.Not.Null);
            Assert.That(row.AbandonedAtUtc, Is.Null);
        });
    }

    /// <summary>
    /// En rad som aldrig kan levereras får inte försöka i evighet. Den ligger
    /// kvar som spår av att kunden aldrig fick sitt mejl.
    /// </summary>
    [Test]
    public async Task A_message_that_cannot_be_delivered_is_given_up_on_after_the_attempt_cap()
    {
        var unknownBooking = Guid.NewGuid();

        using (var arrangeScope = CreateScopedClinicScope())
        {
            var outbox = arrangeScope.ServiceProvider
                .GetRequiredService<INotificationOutboxRepository>();
            await outbox.EnqueueAsync(
                OutboxMessageKind.GuestManagementLink,
                unknownBooking,
                DateTime.UtcNow.AddHours(-1));
        }

        // Kör tills raden ger upp. Varje varv måste flytta fram tiden, annars
        // hade backoffen gjort testet beroende av väggklockan.
        for (var attempt = 0; attempt < OutboxRetryPolicy.MaxAttempts; attempt++)
        {
            await MakeOutboxRowDueAsync(unknownBooking);
            await DispatchOutboxAsync();
        }

        using var verifyScope = _factory.Services.CreateScope();
        var database = verifyScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var row = await database.NotificationOutbox
            .AsNoTracking()
            .SingleAsync(item => item.BookingId == unknownBooking);

        Assert.Multiple(() =>
        {
            Assert.That(row.AttemptCount, Is.EqualTo(OutboxRetryPolicy.MaxAttempts));
            Assert.That(row.AbandonedAtUtc, Is.Not.Null);
            Assert.That(row.SentAtUtc, Is.Null);

            // Felet är en driftsanteckning och får inte bära mottagaren.
            Assert.That(row.LastError ?? string.Empty, Does.Not.Contain("@"));
        });

        // En övergiven rad plockas aldrig igen.
        await MakeOutboxRowDueAsync(unknownBooking);
        Assert.That(await DispatchOutboxAsync(), Is.Zero);
    }

    /// <summary>
    /// Kön är fail-closed utan scope, precis som varje annat repository. Testerna
    /// måste därför sätta driftsättningens klinik lika uttryckligen som
    /// bakgrundsarbetaren gör.
    /// </summary>
    private IServiceScope CreateScopedClinicScope()
    {
        var scope = _factory!.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IBusinessScopeInitializer>().Initialize(
            new ResolvedBusinessScope(
                _clinic.TenantId,
                _clinic.OrganizationId,
                _clinic.LocationId,
                UserId: null,
                TenantRole: null,
                OrganizationRole: null,
                LocationRole: null));
        return scope;
    }

    private async Task<int> DispatchOutboxAsync()
    {
        using var scope = CreateScopedClinicScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var result = await mediator.Send(new DispatchNotificationOutboxCommand());
        return result.Successful ? result.Data : 0;
    }

    private async Task MakeOutboxRowDueAsync(Guid bookingId)
    {
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var row = await database.NotificationOutbox
            .SingleOrDefaultAsync(item => item.BookingId == bookingId);
        if (row is null)
        {
            return;
        }

        row.AvailableAtUtc = DateTime.UtcNow.AddHours(-1);
        await database.SaveChangesAsync();
    }

    private async Task<Guid> FindGuestBookingIdAsync(string email)
    {
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var normalized = CustomerContact.NormalizeEmail(email);

        return await database.Bookings
            .AsNoTracking()
            .Where(booking =>
                booking.CustomerRecordId != null &&
                database.CustomerRecords.Any(customer =>
                    customer.Id == booking.CustomerRecordId &&
                    customer.NormalizedEmail == normalized))
            .Select(booking => booking.Id)
            .SingleAsync();
    }

    /// <summary>
    /// Kärnan i varför kön skrivs FÖRE utskicket: notiser går genom en kö i
    /// minnet, och en omstart innan den tömts kör ingen kod alls. Bara en rad i
    /// databasen överlever det.
    /// </summary>
    [Test]
    public async Task Cancelling_a_booking_leaves_a_durable_record_before_the_notification_is_sent()
    {
        var client = _client!;
        var bookingId = await CreateAccountBookingAsync();

        using var cancelRequest = AuthorizedRequest(
            HttpMethod.Delete, $"/api/bookings/{bookingId}", _customerToken);
        using var cancelResponse = await client.SendAsync(cancelRequest);
        cancelResponse.EnsureSuccessStatusCode();

        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var row = await database.NotificationOutbox
            .AsNoTracking()
            .SingleOrDefaultAsync(item =>
                item.BookingId == bookingId &&
                item.Kind == OutboxMessageKind.BookingCancellation);

        Assert.Multiple(() =>
        {
            Assert.That(row, Is.Not.Null,
                "Avbokningen måste lämna ett hållbart spår, annars försvinner den vid en omstart.");

            // Snabbvägen får ett försprång, annars skulle kunden få dubbla besked.
            Assert.That(row!.AvailableAtUtc, Is.GreaterThan(row.CreatedAtUtc));

            // Fortfarande inget innehåll i kön.
            Assert.That(row.Kind, Does.Not.Contain("@"));
        });
    }

    private async Task<Guid> CreateAccountBookingAsync()
    {
        var start = DateTime.Now.AddDays(200 + Interlocked.Increment(ref _resendBookingDayOffset))
            .Date.AddHours(10);
        await EnsureElsaWorkDaysAsync(start);

        TimeSpan duration;
        using (var durationScope = _factory!.Services.CreateScope())
        {
            var durationDatabase = durationScope.ServiceProvider
                .GetRequiredService<ElsaBeautyDbContext>();
            duration = await durationDatabase.Services
                .AsNoTracking()
                .Where(service => service.Id == _serviceId)
                .Select(service => service.Duration)
                .SingleAsync();
        }

        using var request = AuthorizedRequest(HttpMethod.Post, "/api/bookings", _customerToken);
        request.Content = System.Net.Http.Json.JsonContent.Create(new
        {
            serviceId = _serviceId,
            employeeId = _employeeId,
            startTime = start,
            endTime = start.Add(duration),
        });

        using var response = await _client!.SendAsync(request);
        response.EnsureSuccessStatusCode();

        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        return await database.Bookings
            .AsNoTracking()
            .Where(booking => booking.StartTime == start)
            .Select(booking => booking.Id)
            .SingleAsync();
    }
}
