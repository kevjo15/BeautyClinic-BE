using System.Net;
using System.Net.Http.Json;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Infrastructure_Layer.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

/// <summary>
/// ADR 0022 genom den riktiga transporten: anonym gästbokning, verifierad
/// e-post, kundpost utan Identity och en hanteringslänk som bara öppnar sin
/// egen bokning.
/// </summary>
public sealed partial class ConversationTransportIntegrationTests
{
    [Test]
    public async Task Guest_can_book_without_an_account_and_manage_only_that_booking()
    {
        var client = _client!;
        var startTime = DateTime.Now.AddDays(140).Date.AddHours(10);
        await EnsureElsaWorkDaysAsync(startTime);
        var guestEmail = $"guest-{Guid.NewGuid():N}@example.test";

        int identityCountBefore;
        using (var arrangeScope = _factory!.Services.CreateScope())
        {
            var database = arrangeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            identityCountBefore = await database.Users.CountAsync();
        }

        // 1. Starta sessionen helt anonymt — ingen Authorization-header.
        using var startResponse = await client.PostAsJsonAsync(
            "/api/public/booking-sessions",
            new
            {
                serviceId = _serviceId,
                employeeId = _employeeId,
                startTime,
                contact = new
                {
                    firstName = "Gustav",
                    lastName = "Gäst",
                    email = guestEmail,
                    phoneNumber = "070-123 45 67",
                },
            });
        var session = await startResponse.Content.ReadFromJsonAsync<GuestBookingSessionDTO>()
            ?? throw new InvalidOperationException("Guest session response was empty.");

        var emailedCode = _factory.GuestEmails.LastCode;
        var startBody = await ReadRawAsync(startResponse);

        // 2. Fel kod räknas som ett försök och släpper inte igenom.
        using var wrongCodeResponse = await client.PostAsJsonAsync(
            $"/api/public/booking-sessions/{session.SessionId}/verify",
            new { code = "000000" });

        // 3. Bokning innan verifiering nekas.
        using var prematureBookingResponse = await client.PostAsync(
            $"/api/public/booking-sessions/{session.SessionId}/book", null);

        using var verifyResponse = await client.PostAsJsonAsync(
            $"/api/public/booking-sessions/{session.SessionId}/verify",
            new { code = emailedCode });

        using var bookResponse = await client.PostAsync(
            $"/api/public/booking-sessions/{session.SessionId}/book", null);
        var created = await bookResponse.Content.ReadFromJsonAsync<GuestBookingCreatedDTO>()
            ?? throw new InvalidOperationException("Guest booking response was empty.");
        var bookBody = await ReadRawAsync(bookResponse);
        var managementToken = _factory.GuestEmails.LastManagementToken;

        // 4. Ett rått boknings-ID är ingen behörighet; bara token öppnar bokningen.
        using var noTokenRequest = new HttpRequestMessage(
            HttpMethod.Get, "/api/public/bookings/manage");
        using var noTokenResponse = await client.SendAsync(noTokenRequest);

        using var forgedTokenResponse = await SendManagedAsync(
            HttpMethod.Get, "not-the-real-token");

        using var readResponse = await SendManagedAsync(HttpMethod.Get, managementToken!);
        var managed = await readResponse.Content.ReadFromJsonAsync<GuestBookingDTO>();

        using var cancelResponse = await SendManagedAsync(HttpMethod.Delete, managementToken!);
        using var readAfterCancelResponse = await SendManagedAsync(HttpMethod.Get, managementToken!);
        var managedAfterCancel = await readAfterCancelResponse.Content
            .ReadFromJsonAsync<GuestBookingDTO>();

        using var verificationScope = _factory.Services.CreateScope();
        var verification = verificationScope.ServiceProvider
            .GetRequiredService<ElsaBeautyDbContext>();
        var identityCountAfter = await verification.Users.CountAsync();
        var persistedSession = await verification.GuestBookingSessions
            .AsNoTracking()
            .SingleAsync(item => item.Id == session.SessionId);
        var customer = await verification.CustomerRecords
            .AsNoTracking()
            .SingleAsync(item => item.NormalizedEmail == guestEmail.ToUpperInvariant());
        var booking = await verification.Bookings
            .AsNoTracking()
            .SingleAsync(item => item.CustomerRecordId == customer.Id);
        var grant = await verification.BookingManagementGrants
            .AsNoTracking()
            .SingleAsync(item => item.BookingId == booking.Id);
        var guestAuditRows = await verification.AuditEvents
            .AsNoTracking()
            .Where(item =>
                item.TargetId == session.SessionId.ToString() ||
                item.TargetId == booking.Id.ToString() ||
                item.TargetId == grant.Id.ToString())
            .ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(startResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(session.MaskedEmail, Is.EqualTo($"g***@{guestEmail.Split('@')[1]}"));
            Assert.That(emailedCode, Is.Not.Null.And.Length.EqualTo(6));
            Assert.That(startBody, Does.Not.Contain(emailedCode!),
                "Koden får bara finnas i mejlet, aldrig i API-svaret.");

            Assert.That(wrongCodeResponse.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(prematureBookingResponse.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(verifyResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(persistedSession.AttemptCount, Is.EqualTo(1));
            Assert.That(persistedSession.VerifiedAtUtc, Is.Not.Null);
            Assert.That(persistedSession.ConsumedAtUtc, Is.Not.Null);
            Assert.That(persistedSession.CodeHash, Is.Not.EqualTo(emailedCode));

            // Verifieringen skapar ingen inloggning och ingen Identity.
            Assert.That(identityCountAfter, Is.EqualTo(identityCountBefore));
            Assert.That(customer.LinkedUserId, Is.Null);

            Assert.That(bookResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(created.ManagementLinkSent, Is.True);
            Assert.That(managementToken, Is.Not.Null.And.Not.Empty);
            Assert.That(bookBody, Does.Not.Contain(managementToken!),
                "Hanteringstoken får aldrig returneras i ett API-svar.");
            Assert.That(bookBody, Does.Not.Contain(booking.Id.ToString()));

            // Servern äger scope, källa, ägarskap, varaktighet och betalningsstatus.
            Assert.That(booking.UserId, Is.Null);
            Assert.That(booking.Source, Is.EqualTo(BookingSource.GuestOnline));
            Assert.That(booking.TenantId, Is.EqualTo(_clinic.TenantId));
            Assert.That(booking.OrganizationId, Is.EqualTo(_clinic.OrganizationId));
            Assert.That(booking.LocationId, Is.EqualTo(_clinic.LocationId));
            Assert.That(booking.PaymentStatus, Is.EqualTo(PaymentStatus.None));
            Assert.That(booking.StripePaymentIntentId, Is.Null);
            Assert.That(booking.ConversationId, Is.Null, "Gästbokning skapar ingen chatt.");
            Assert.That(grant.TokenHash, Is.Not.EqualTo(managementToken));
            Assert.That(grant.ExpiresAtUtc,
                Is.GreaterThan(SwedishTime.ToUtc(booking.EndTime).AddDays(29)));

            // Bara giltig token öppnar bokningen.
            Assert.That(noTokenResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(forgedTokenResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(readResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(managed!.ServiceName, Is.Not.Empty);
            Assert.That(managed.CanCancel, Is.True);

            Assert.That(cancelResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(readAfterCancelResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK),
                "En avbokad bokning ska förbli läsbar via sin giltiga länk.");
            Assert.That(managedAfterCancel!.Status, Is.EqualTo(nameof(BookingStatus.Cancelled)));
            Assert.That(managedAfterCancel.CanCancel, Is.False);

            // Audit bär ID:n och strukturella flaggor — aldrig PII eller hemligheter.
            Assert.That(guestAuditRows.Select(row => row.Action), Does.Contain(AuditActions.GuestSessionStarted));
            Assert.That(guestAuditRows.Select(row => row.Action), Does.Contain(AuditActions.GuestSessionVerified));
            Assert.That(guestAuditRows.Select(row => row.Action), Does.Contain(AuditActions.GuestVerificationFailed));
            Assert.That(guestAuditRows.Select(row => row.Action), Does.Contain(AuditActions.BookingManagementGrantIssued));
            Assert.That(guestAuditRows.Select(row => row.Action), Does.Contain(AuditActions.BookingCreated));
            Assert.That(guestAuditRows.Select(row => row.Action), Does.Contain(AuditActions.BookingCancelled));
            foreach (var row in guestAuditRows)
            {
                Assert.That(row.TenantId, Is.EqualTo(_clinic.TenantId));
                Assert.That(row.Metadata ?? string.Empty, Does.Not.Contain(guestEmail));
                Assert.That(row.Metadata ?? string.Empty, Does.Not.Contain("Gustav"));
                Assert.That(row.Metadata ?? string.Empty, Does.Not.Contain("0701234567"));
                Assert.That(row.Metadata ?? string.Empty, Does.Not.Contain(emailedCode!));
                Assert.That(row.Metadata ?? string.Empty, Does.Not.Contain(managementToken!));
            }
        });
    }

    /// <summary>
    /// Varje anrop den publika bokningssidan gör måste fungera utan token. Den
    /// första versionen missade medarbetarlistan, vilket stoppade flödet på
    /// steg 2 — alla enhets- och browsertester hade fejkat just det anropet.
    /// </summary>
    [Test]
    public async Task Every_call_the_public_booking_page_makes_works_without_a_token()
    {
        var client = _client!;
        var date = DateTime.Now.AddDays(170).Date;

        using var servicesResponse = await client.GetAsync("/api/services");
        using var employeesResponse = await client.GetAsync(
            $"/api/public/booking/employees?serviceId={_serviceId}");
        using var availabilityResponse = await client.GetAsync(
            $"/api/bookings/availability?serviceId={_serviceId}&employeeId={_employeeId}&date={date:yyyy-MM-dd}");

        var employeesBody = await employeesResponse.Content.ReadAsStringAsync();
        var employees = await employeesResponse.Content
            .ReadFromJsonAsync<List<PublicEmployeeDTO>>() ?? [];

        // Den inloggade motsvarigheten bär personalens e-post och måste förbli skyddad.
        using var protectedResponse = await client.GetAsync(
            $"/api/users/employees?serviceId={_serviceId}");

        using var unknownServiceResponse = await client.GetAsync(
            $"/api/public/booking/employees?serviceId={Guid.NewGuid()}");
        var unknownServiceEmployees = await unknownServiceResponse.Content
            .ReadFromJsonAsync<List<PublicEmployeeDTO>>() ?? [];

        Assert.Multiple(() =>
        {
            Assert.That(servicesResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(employeesResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(availabilityResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));

            Assert.That(employees.Any(employee => employee.Id == _employeeId), Is.True,
                "Den bokningsbara medarbetaren måste synas för en besökare utan konto.");
            Assert.That(employeesBody, Does.Not.Contain("@"),
                "Personalens e-postadresser får inte lämna servern publikt.");

            Assert.That(protectedResponse.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(unknownServiceEmployees, Is.Empty,
                "En okänd behandling ska ge tom lista, inte hela personallistan.");
        });
    }

    [Test]
    public async Task Guest_management_token_from_another_organization_is_not_accepted()
    {
        var secondary = await SeedSecondaryCatalogAsync();
        var foreignBookingId = Guid.NewGuid();
        const string foreignToken = "foreign-organization-management-token";

        using (var arrangeScope = _factory!.Services.CreateScope())
        {
            var database = arrangeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            var protector = arrangeScope.ServiceProvider
                .GetRequiredService<IGuestSecretProtector>();
            var foreignCustomerId = Guid.NewGuid();
            database.CustomerRecords.Add(new CustomerRecordModel
            {
                Id = foreignCustomerId,
                TenantId = secondary.TenantId,
                OrganizationId = secondary.OrganizationId,
                FirstName = "Foreign",
                LastName = "Guest",
                Email = "foreign-guest@example.test",
                NormalizedEmail = "FOREIGN-GUEST@EXAMPLE.TEST",
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow,
            });
            database.Bookings.Add(new BookingModel
            {
                Id = foreignBookingId,
                TenantId = secondary.TenantId,
                OrganizationId = secondary.OrganizationId,
                LocationId = secondary.LocationId,
                CustomerRecordId = foreignCustomerId,
                ServiceId = secondary.ServiceId,
                StartTime = DateTime.Now.AddDays(150).Date.AddHours(10),
                EndTime = DateTime.Now.AddDays(150).Date.AddHours(11),
                Source = BookingSource.GuestOnline,
            });
            database.BookingManagementGrants.Add(new BookingManagementGrantModel
            {
                Id = Guid.NewGuid(),
                TenantId = secondary.TenantId,
                OrganizationId = secondary.OrganizationId,
                LocationId = secondary.LocationId,
                BookingId = foreignBookingId,
                TokenHash = protector.Hash(foreignToken),
                ExpiresAtUtc = DateTime.UtcNow.AddDays(30),
                CreatedAtUtc = DateTime.UtcNow,
            });
            await database.SaveChangesAsync();
        }

        using var readResponse = await SendManagedAsync(HttpMethod.Get, foreignToken);
        using var cancelResponse = await SendManagedAsync(HttpMethod.Delete, foreignToken);

        using var verificationScope = _factory.Services.CreateScope();
        var verification = verificationScope.ServiceProvider
            .GetRequiredService<ElsaBeautyDbContext>();
        var foreignBooking = await verification.Bookings
            .AsNoTracking()
            .SingleAsync(item => item.Id == foreignBookingId);

        Assert.Multiple(() =>
        {
            Assert.That(readResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(cancelResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(foreignBooking.Status, Is.EqualTo(BookingStatus.Active),
                "En token utanför den resolvade scopen får inte avboka något.");
        });
    }

    private Task<HttpResponseMessage> SendManagedAsync(HttpMethod method, string token)
    {
        var request = new HttpRequestMessage(method, "/api/public/bookings/manage");
        request.Headers.TryAddWithoutValidation("Authorization", $"BookingToken {token}");
        return _client!.SendAsync(request);
    }

    private static Task<string> ReadRawAsync(HttpResponseMessage response) =>
        response.Content.ReadAsStringAsync();
}
