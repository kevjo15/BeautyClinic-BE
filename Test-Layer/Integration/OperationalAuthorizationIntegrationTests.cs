using Application_Layer.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain_Layer.Models;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

public sealed partial class ConversationTransportIntegrationTests
{
    [Test]
    public async Task Booking_owner_and_employee_can_read_while_outsider_gets_not_found()
    {
        using var ownerRequest = AuthorizedRequest(HttpMethod.Get, $"/api/bookings/{_bookingId}", _customerToken);
        using var ownerResponse = await _client!.SendAsync(ownerRequest);

        using var employeeRequest = AuthorizedRequest(HttpMethod.Get, $"/api/bookings/{_bookingId}", _employeeToken);
        using var employeeResponse = await _client.SendAsync(employeeRequest);

        using var outsiderRequest = AuthorizedRequest(HttpMethod.Get, $"/api/bookings/{_bookingId}", _outsiderToken);
        using var outsiderResponse = await _client.SendAsync(outsiderRequest);

        Assert.Multiple(() =>
        {
            Assert.That(ownerResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(employeeResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(outsiderResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task Outsider_cannot_update_or_cancel_booking_and_booking_remains_unchanged()
    {
        using var beforeScope = _factory!.Services.CreateScope();
        var beforeDatabase = beforeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var originalStartTime = await beforeDatabase.Bookings
            .Where(booking => booking.Id == _bookingId)
            .Select(booking => booking.StartTime)
            .SingleAsync();

        using var updateRequest = AuthorizedRequest(HttpMethod.Put, $"/api/bookings/{_bookingId}", _outsiderToken);
        updateRequest.Content = JsonContent.Create(new
        {
            serviceId = _serviceId,
            startTime = originalStartTime.AddDays(1),
            endTime = originalStartTime.AddDays(1).AddMinutes(30),
            employeeId = _employeeId
        });
        using var updateResponse = await _client!.SendAsync(updateRequest);

        using var cancelRequest = AuthorizedRequest(HttpMethod.Delete, $"/api/bookings/{_bookingId}", _outsiderToken);
        using var cancelResponse = await _client.SendAsync(cancelRequest);

        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var persistedBooking = await database.Bookings
            .Where(booking => booking.Id == _bookingId)
            .Select(booking => new { booking.Status, booking.StartTime })
            .SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(updateResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(cancelResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(persistedBooking.Status, Is.EqualTo(BookingStatus.Active));
            Assert.That(persistedBooking.StartTime, Is.EqualTo(originalStartTime));
        });
    }

    [Test]
    public async Task Booking_create_ignores_client_supplied_user_id()
    {
        var startTime = DateTime.Now.AddDays(60).Date.AddHours(13);
        await EnsureElsaWorkDaysAsync(startTime);
        using var request = AuthorizedRequest(HttpMethod.Post, "/api/bookings", _customerToken);
        request.Content = JsonContent.Create(new
        {
            userId = _outsiderId,
            serviceId = _serviceId,
            startTime,
            endTime = startTime.AddMinutes(30),
            employeeId = _employeeId
        });

        using var response = await _client!.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        await using var responseStream = await response.Content.ReadAsStreamAsync();
        using var responseJson = await JsonDocument.ParseAsync(responseStream);
        var bookingId = responseJson.RootElement.GetProperty("id").GetGuid();

        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var persistedUserId = await database.Bookings
            .Where(booking => booking.Id == bookingId)
            .Select(booking => booking.UserId)
            .SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(persistedUserId, Is.EqualTo(_customerId.ToString()));
            Assert.That(persistedUserId, Is.Not.EqualTo(_outsiderId));
        });
    }

    [Test]
    public async Task Schedule_write_requires_staff_and_employee_can_only_write_own_schedule()
    {
        var schedule = JsonContent.Create(new[]
        {
            new
            {
                dayOfWeek = (int)DayOfWeek.Monday,
                startTime = "09:00:00",
                endTime = "17:00:00"
            }
        });

        using var customerRequest = AuthorizedRequest(HttpMethod.Put, $"/api/schedules/{_employeeId}", _customerToken);
        customerRequest.Content = JsonContent.Create(Array.Empty<object>());
        using var customerResponse = await _client!.SendAsync(customerRequest);

        using var otherIdentityRequest = AuthorizedRequest(HttpMethod.Put, $"/api/schedules/{_outsiderId}", _employeeToken);
        otherIdentityRequest.Content = JsonContent.Create(Array.Empty<object>());
        using var otherIdentityResponse = await _client.SendAsync(otherIdentityRequest);

        using var ownRequest = AuthorizedRequest(HttpMethod.Put, $"/api/schedules/{_employeeId}", _employeeToken);
        ownRequest.Content = schedule;
        using var ownResponse = await _client.SendAsync(ownRequest);

        Assert.Multiple(() =>
        {
            Assert.That(customerResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(otherIdentityResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(ownResponse.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        });
    }

    [Test]
    public async Task Raw_schedule_reads_require_staff_and_employee_can_only_read_own_schedule()
    {
        using var anonymousSchedule = await _client!.GetAsync($"/api/schedules/{_employeeId}");
        using var anonymousWorkDays = await _client.GetAsync(
            $"/api/workdays/{_employeeId}?from=2026-07-20&to=2026-07-26");

        using var customerScheduleRequest = AuthorizedRequest(
            HttpMethod.Get, $"/api/schedules/{_employeeId}", _customerToken);
        using var customerSchedule = await _client.SendAsync(customerScheduleRequest);

        using var otherEmployeeScheduleRequest = AuthorizedRequest(
            HttpMethod.Get, $"/api/schedules/{_outsiderId}", _employeeToken);
        using var otherEmployeeSchedule = await _client.SendAsync(otherEmployeeScheduleRequest);

        using var ownScheduleRequest = AuthorizedRequest(
            HttpMethod.Get, $"/api/schedules/{_employeeId}", _employeeToken);
        using var ownSchedule = await _client.SendAsync(ownScheduleRequest);

        using var ownWorkDaysRequest = AuthorizedRequest(
            HttpMethod.Get,
            $"/api/workdays/{_employeeId}?from=2026-07-20&to=2026-07-26",
            _employeeToken);
        using var ownWorkDays = await _client.SendAsync(ownWorkDaysRequest);

        Assert.Multiple(() =>
        {
            Assert.That(anonymousSchedule.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(anonymousWorkDays.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(customerSchedule.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(otherEmployeeSchedule.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(ownSchedule.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(ownWorkDays.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task Payment_setup_requires_authentication_and_authenticated_request_reaches_handler()
    {
        using var anonymousResponse = await _client!.PostAsync("/api/payments/setup-intent", content: null);

        using var customerRequest = AuthorizedRequest(HttpMethod.Post, "/api/payments/setup-intent", _customerToken);
        using var customerResponse = await _client.SendAsync(customerRequest);
        var failureMessage = await customerResponse.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(anonymousResponse.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(customerResponse.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

            // ADR 0005: den autentiserade begäran når handlern och stoppas där av
            // att kliniken saknar anslutet Stripe-konto — inte av saknade nycklar.
            // Meddelandet är detsamma oavsett orsak; kunden kan inte åtgärda något.
            Assert.That(failureMessage, Does.Contain(MerchantPaymentContext.UnavailableMessage));
        });
    }
}
