using System.Net;
using System.Net.Http.Json;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Infrastructure_Layer.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

public sealed partial class ConversationTransportIntegrationTests
{
    [Test]
    public async Task Reception_customer_and_booking_flow_is_scoped_and_creates_no_identity()
    {
        var adminToken = await LoginAsync("admin@elsabeauty.se", "Password123!");
        var secondary = await SeedSecondaryCatalogAsync();
        var foreignCustomerId = Guid.NewGuid();
        int identityCountBefore;
        using (var arrangeScope = _factory!.Services.CreateScope())
        {
            var database = arrangeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            identityCountBefore = await database.Users.CountAsync();
            database.CustomerRecords.Add(new CustomerRecordModel
            {
                Id = foreignCustomerId,
                TenantId = secondary.TenantId,
                OrganizationId = secondary.OrganizationId,
                FirstName = "Foreign",
                LastName = "Customer",
                Email = "foreign-customer@example.test",
                NormalizedEmail = "FOREIGN-CUSTOMER@EXAMPLE.TEST",
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow,
            });
            await database.SaveChangesAsync();
        }

        using var foreignSearchRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/bookings/reception/customers?query=foreign-customer",
            adminToken);
        using var foreignSearchResponse = await _client!.SendAsync(foreignSearchRequest);
        var foreignSearch = await foreignSearchResponse.Content
            .ReadFromJsonAsync<List<ReceptionCustomerDTO>>() ?? [];

        using var createCustomerRequest = AuthorizedRequest(
            HttpMethod.Post,
            "/api/bookings/reception/customers",
            adminToken);
        createCustomerRequest.Content = JsonContent.Create(new CreateReceptionCustomerDTO
        {
            FirstName = "Reception",
            LastName = "Customer",
            PhoneNumber = "070-123 45 67",
        });
        using var createCustomerResponse = await _client.SendAsync(createCustomerRequest);
        var localCustomer = await createCustomerResponse.Content
            .ReadFromJsonAsync<ReceptionCustomerDTO>()
            ?? throw new InvalidOperationException("Customer response was empty.");

        using var foreignBookingRequest = AuthorizedRequest(
            HttpMethod.Post,
            "/api/bookings/reception/bookings",
            adminToken);
        foreignBookingRequest.Content = JsonContent.Create(new CreateReceptionBookingDTO
        {
            CustomerRecordId = foreignCustomerId,
            ServiceId = _serviceId,
            EmployeeId = _employeeId,
            StartTime = DateTime.Now.AddDays(122).Date.AddHours(10),
            Source = "StaffAssisted",
        });
        using var foreignBookingResponse = await _client.SendAsync(foreignBookingRequest);

        var startTime = DateTime.Now.AddDays(123).Date.AddHours(10);
        await EnsureElsaWorkDaysAsync(startTime);
        using var createBookingRequest = AuthorizedRequest(
            HttpMethod.Post,
            "/api/bookings/reception/bookings",
            adminToken);
        createBookingRequest.Content = JsonContent.Create(new CreateReceptionBookingDTO
        {
            CustomerRecordId = localCustomer!.Id,
            ServiceId = _serviceId,
            EmployeeId = _employeeId,
            StartTime = startTime,
            Source = "WalkIn",
        });
        using var createBookingResponse = await _client.SendAsync(createBookingRequest);
        var booking = await createBookingResponse.Content.ReadFromJsonAsync<BookingDTO>()
            ?? throw new InvalidOperationException("Booking response was empty.");

        using var verificationScope = _factory.Services.CreateScope();
        var verificationDatabase = verificationScope.ServiceProvider
            .GetRequiredService<ElsaBeautyDbContext>();
        var identityCountAfter = await verificationDatabase.Users.CountAsync();
        var persistedCustomer = await verificationDatabase.CustomerRecords
            .AsNoTracking()
            .SingleAsync(item => item.Id == localCustomer.Id);
        var persistedBooking = await verificationDatabase.Bookings
            .AsNoTracking()
            .SingleAsync(item => item.Id == booking.Id);
        var createAudit = await verificationDatabase.AuditEvents
            .AsNoTracking()
            .SingleAsync(item =>
                item.Action == AuditActions.CustomerRecordCreated &&
                item.TargetId == localCustomer.Id.ToString());
        var bookingAudit = await verificationDatabase.AuditEvents
            .AsNoTracking()
            .SingleAsync(item =>
                item.Action == AuditActions.BookingCreated &&
                item.TargetId == booking.Id.ToString());

        Assert.Multiple(() =>
        {
            Assert.That(foreignSearchResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(foreignSearch, Is.Empty);
            Assert.That(createCustomerResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(foreignBookingResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(createBookingResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(identityCountAfter, Is.EqualTo(identityCountBefore));
            Assert.That(persistedCustomer.TenantId, Is.EqualTo(_clinic.TenantId));
            Assert.That(persistedCustomer.OrganizationId, Is.EqualTo(_clinic.OrganizationId));
            Assert.That(persistedCustomer.LinkedUserId, Is.Null);
            Assert.That(persistedBooking.TenantId, Is.EqualTo(_clinic.TenantId));
            Assert.That(persistedBooking.OrganizationId, Is.EqualTo(_clinic.OrganizationId));
            Assert.That(persistedBooking.LocationId, Is.EqualTo(_clinic.LocationId));
            Assert.That(persistedBooking.UserId, Is.Null);
            Assert.That(persistedBooking.CustomerRecordId, Is.EqualTo(localCustomer.Id));
            Assert.That(persistedBooking.Source, Is.EqualTo(BookingSource.WalkIn));
            Assert.That(persistedBooking.EndTime - persistedBooking.StartTime,
                Is.EqualTo(booking.EndTime - booking.StartTime));
            Assert.That(createAudit.Metadata, Is.Null);
            Assert.That(bookingAudit.Metadata, Does.Not.Contain("Reception"));
            Assert.That(bookingAudit.Metadata, Does.Not.Contain("070"));
        });
    }
}
