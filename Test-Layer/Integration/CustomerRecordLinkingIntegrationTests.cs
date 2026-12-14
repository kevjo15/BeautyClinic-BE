using System.Net;
using System.Net.Http.Json;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Infrastructure_Layer.Database;
using Infrastructure_Layer.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

/// <summary>
/// ADR 0022: en gäst som senare skapar konto med samma bekräftade adress kan
/// koppla sin klinikpost — och först då blir gästbokningen synlig och möjlig
/// att avboka från kontot.
/// </summary>
public sealed partial class ConversationTransportIntegrationTests
{
    [Test]
    public async Task Guest_booking_becomes_account_owned_only_after_an_explicit_link()
    {
        var client = _client!;
        var startTime = DateTime.Now.AddDays(160).Date.AddHours(10);
        await EnsureElsaWorkDaysAsync(startTime);
        var guestEmail = $"linkable-{Guid.NewGuid():N}@example.test";
        const string password = "LinkTest123!";

        // 1. Gästen bokar utan konto.
        using var startResponse = await client.PostAsJsonAsync(
            "/api/public/booking-sessions",
            new
            {
                serviceId = _serviceId,
                employeeId = _employeeId,
                startTime,
                contact = new
                {
                    firstName = "Lena",
                    lastName = "Länk",
                    email = guestEmail,
                    phoneNumber = "070-765 43 21",
                },
            });
        var session = await startResponse.Content.ReadFromJsonAsync<GuestBookingSessionDTO>()
            ?? throw new InvalidOperationException("Guest session response was empty.");
        using var verifyResponse = await client.PostAsJsonAsync(
            $"/api/public/booking-sessions/{session.SessionId}/verify",
            new { code = _factory!.GuestEmails.LastCode });
        verifyResponse.EnsureSuccessStatusCode();
        using var bookResponse = await client.PostAsync(
            $"/api/public/booking-sessions/{session.SessionId}/book", null);
        bookResponse.EnsureSuccessStatusCode();

        // 2. Samma person skapar ett konto med samma, bekräftade adress.
        var linkedUserId = await CreateConfirmedCustomerAsync(guestEmail, password);
        var strangerEmail = $"stranger-{Guid.NewGuid():N}@example.test";
        await CreateConfirmedCustomerAsync(strangerEmail, password);
        // Tokens genereras direkt, som i övriga integrationstester. Att logga in
        // via endpointen skulle äta av den delade inloggningskvoten och slå ut
        // ett senare test i samma svit.
        var linkedToken = await GenerateAccessTokenAsync(guestEmail);
        var strangerToken = await GenerateAccessTokenAsync(strangerEmail);

        // 3. Före kopplingen äger kontot ingenting.
        using var beforeRequest = AuthorizedRequest(HttpMethod.Get, "/api/bookings/me", linkedToken);
        using var beforeResponse = await client.SendAsync(beforeRequest);
        var beforeBookings = await beforeResponse.Content.ReadFromJsonAsync<List<BookingDTO>>() ?? [];

        using var statusRequest = AuthorizedRequest(HttpMethod.Get, "/api/me/customer-record", linkedToken);
        using var statusResponse = await client.SendAsync(statusRequest);
        var status = await statusResponse.Content.ReadFromJsonAsync<CustomerRecordLinkStatusDTO>();

        using var strangerStatusRequest = AuthorizedRequest(
            HttpMethod.Get, "/api/me/customer-record", strangerToken);
        using var strangerStatusResponse = await client.SendAsync(strangerStatusRequest);
        var strangerStatus = await strangerStatusResponse.Content
            .ReadFromJsonAsync<CustomerRecordLinkStatusDTO>();

        // 4. Kopplingen är en uttrycklig åtgärd och ska tåla att göras om.
        using var linkRequest = AuthorizedRequest(
            HttpMethod.Post, "/api/me/customer-record/link", linkedToken);
        using var linkResponse = await client.SendAsync(linkRequest);
        using var repeatLinkRequest = AuthorizedRequest(
            HttpMethod.Post, "/api/me/customer-record/link", linkedToken);
        using var repeatLinkResponse = await client.SendAsync(repeatLinkRequest);

        using var strangerLinkRequest = AuthorizedRequest(
            HttpMethod.Post, "/api/me/customer-record/link", strangerToken);
        using var strangerLinkResponse = await client.SendAsync(strangerLinkRequest);

        // 5. Efter kopplingen syns bokningen — och går att avboka från kontot.
        using var afterRequest = AuthorizedRequest(HttpMethod.Get, "/api/bookings/me", linkedToken);
        using var afterResponse = await client.SendAsync(afterRequest);
        var afterBookings = await afterResponse.Content.ReadFromJsonAsync<List<BookingDTO>>() ?? [];
        var linkedBooking = afterBookings.SingleOrDefault(item => item.StartTime == startTime);

        using var strangerCancelRequest = AuthorizedRequest(
            HttpMethod.Delete, $"/api/bookings/{linkedBooking?.Id}", strangerToken);
        using var strangerCancelResponse = await client.SendAsync(strangerCancelRequest);

        using var cancelRequest = AuthorizedRequest(
            HttpMethod.Delete, $"/api/bookings/{linkedBooking?.Id}", linkedToken);
        using var cancelResponse = await client.SendAsync(cancelRequest);

        using var verificationScope = _factory.Services.CreateScope();
        var verification = verificationScope.ServiceProvider
            .GetRequiredService<ElsaBeautyDbContext>();
        var record = await verification.CustomerRecords
            .AsNoTracking()
            .SingleAsync(item => item.NormalizedEmail == guestEmail.ToUpperInvariant());
        var linkAudit = await verification.AuditEvents
            .AsNoTracking()
            .SingleAsync(item =>
                item.Action == AuditActions.CustomerRecordLinked &&
                item.TargetId == record.Id.ToString());
        var persistedBooking = await verification.Bookings
            .AsNoTracking()
            .SingleAsync(item => item.Id == linkedBooking!.Id);

        Assert.Multiple(() =>
        {
            Assert.That(beforeBookings.Any(item => item.StartTime == startTime), Is.False,
                "Gästbokningen får inte synas innan kopplingen.");
            Assert.That(status!.CanLink, Is.True);
            Assert.That(status.IsLinked, Is.False);

            // En annan person med en annan adress har inget att koppla.
            Assert.That(strangerStatus!.CanLink, Is.False);
            Assert.That(strangerStatus.IsLinked, Is.False);
            Assert.That(strangerLinkResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));

            Assert.That(linkResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(repeatLinkResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK),
                "Ett omförsök ska vara ofarligt, inte ett fel.");
            Assert.That(record.LinkedUserId, Is.EqualTo(linkedUserId));

            Assert.That(linkedBooking, Is.Not.Null, "Bokningen ska synas efter kopplingen.");
            Assert.That(linkedBooking!.UserId, Is.Null, "Ägarskapet ligger kvar på kundposten.");
            Assert.That(linkedBooking.Source, Is.EqualTo("GuestOnline"));

            Assert.That(strangerCancelResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound),
                "En annan inloggad kund får inte avboka den kopplade bokningen.");
            Assert.That(cancelResponse.IsSuccessStatusCode, Is.True);
            Assert.That(persistedBooking.Status.ToString(), Is.EqualTo("Cancelled"));

            // Audit bär bara ID:n.
            Assert.That(linkAudit.Metadata, Is.Null);
            Assert.That(linkAudit.ActorId, Is.EqualTo(linkedUserId));
            Assert.That(linkAudit.TenantId, Is.EqualTo(_clinic.TenantId));
        });
    }

    private async Task<string> CreateConfirmedCustomerAsync(string email, string password)
    {
        using var scope = _factory!.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FirstName = "Lena",
            LastName = "Länk",
        };

        var created = await userManager.CreateAsync(user, password);
        if (!created.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not create the linking fixture user: {string.Join(", ", created.Errors.Select(error => error.Description))}");
        }

        await userManager.AddToRoleAsync(user, "Customer");
        return user.Id;
    }
}
