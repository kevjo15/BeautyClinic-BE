using System.Net;
using System.Net.Http.Json;
using API_Layer.Middleware;
using Application_Layer.DTOs;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

/// <summary>
/// En klinik med flera filialer serveras från en adress, så besökaren pekar ut
/// sin filial själv. Testerna bevisar att pekandet är en förfrågan och inte ett
/// beslut: servern avgör vilken plats som finns, tillhör kliniken och är
/// publicerad, och vägrar hellre än gissar.
/// </summary>
public sealed partial class ConversationTransportIntegrationTests
{
    private const string BranchHeader = BusinessScopeMiddleware.BookingLocationHeader;

    [Test]
    public async Task An_unknown_branch_is_refused_rather_than_quietly_served_by_another()
    {
        var client = _client!;

        using var unknownRequest = new HttpRequestMessage(
            HttpMethod.Get, "/api/public/booking/employees?serviceId=" + _serviceId);
        unknownRequest.Headers.Add(BranchHeader, "finns-inte");
        using var unknownResponse = await client.SendAsync(unknownRequest);
        var unknownBody = await unknownResponse.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(unknownResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));

            // Att falla tillbaka på standardplatsen hade bokat kunden hos fel
            // filial utan att någon märkte det.
            Assert.That(unknownBody, Does.Contain(BusinessScopeMiddleware.UnknownLocationMessage));

            // Kundtexten får inte avslöja hur systemet är byggt.
            Assert.That(unknownBody, Does.Not.Contain("Location"));
            Assert.That(unknownBody, Does.Not.Contain("scope"));
        });
    }

    [Test]
    public async Task A_branch_that_is_not_published_stays_invisible_even_with_the_right_address()
    {
        var client = _client!;

        // Den här driftsättningens egen plats är inte publicerad i testdatan.
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var ownSlug = await database.Locations
            .AsNoTracking()
            .Where(location => location.Id == _clinic.LocationId)
            .Select(location => new { location.Slug, location.IsPublic })
            .SingleAsync();

        using var request = new HttpRequestMessage(
            HttpMethod.Get, "/api/public/booking/employees?serviceId=" + _serviceId);
        request.Headers.Add(BranchHeader, ownSlug.Slug);
        using var response = await client.SendAsync(request);

        Assert.Multiple(() =>
        {
            Assert.That(ownSlug.IsPublic, Is.False, "Testet förutsätter en opublicerad plats.");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task A_published_branch_serves_the_booking_calls()
    {
        var client = _client!;
        string slug;

        using (var arrangeScope = _factory!.Services.CreateScope())
        {
            var database = arrangeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            var location = await database.Locations
                .SingleAsync(item => item.Id == _clinic.LocationId);
            slug = location.Slug;
            location.IsPublic = true;
            await database.SaveChangesAsync();
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, "/api/public/booking/employees?serviceId=" + _serviceId);
            request.Headers.Add(BranchHeader, slug);
            using var response = await client.SendAsync(request);
            var employees = await response.Content.ReadFromJsonAsync<List<PublicEmployeeDTO>>();

            // Versaler och mellanslag i adressfältet får inte hindra bokningen.
            using var sloppyRequest = new HttpRequestMessage(
                HttpMethod.Get, "/api/public/booking/employees?serviceId=" + _serviceId);
            sloppyRequest.Headers.Add(BranchHeader, $"  {slug.ToUpperInvariant()}  ");
            using var sloppyResponse = await client.SendAsync(sloppyRequest);

            Assert.Multiple(() =>
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(employees, Is.Not.Null);
                Assert.That(sloppyResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            });
        }
        finally
        {
            using var restoreScope = _factory.Services.CreateScope();
            var database = restoreScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            var location = await database.Locations
                .SingleAsync(item => item.Id == _clinic.LocationId);
            location.IsPublic = false;
            await database.SaveChangesAsync();
        }
    }

    /// <summary>
    /// Det farligaste fallet: en publicerad plats som tillhör någon annan
    /// klinik. Sluggen är giltig — men inte här.
    /// </summary>
    [Test]
    public async Task A_published_branch_belonging_to_another_clinic_is_refused()
    {
        var client = _client!;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var foreignSlug = $"grannsalongen-{suffix}";

        using (var arrangeScope = _factory!.Services.CreateScope())
        {
            var database = arrangeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            var tenant = new TenantModel
            {
                Id = Guid.NewGuid(),
                Name = "Grannkliniken",
                Slug = $"grannkliniken-{suffix}",
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
            };
            var organization = new OrganizationModel
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                Name = "Grannkliniken",
                Slug = $"grannkliniken-{suffix}",
                IsDefault = false,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
            };
            database.Tenants.Add(tenant);
            database.Organizations.Add(organization);
            database.Locations.Add(new LocationModel
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                OrganizationId = organization.Id,
                Name = "Grannsalongen",
                Slug = foreignSlug,
                TimeZoneId = "Europe/Stockholm",
                AddressLine1 = "Grannvägen 1",
                PostalCode = "411 19",
                City = "Göteborg",
                CountryCode = "SE",
                IsPublic = true,
                IsDefault = true,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
            });
            await database.SaveChangesAsync();
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Get, "/api/public/booking/employees?serviceId=" + _serviceId);
        request.Headers.Add(BranchHeader, foreignSlug);
        using var response = await client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    /// <summary>
    /// Utan adressfält beter sig allt som tidigare. En klinik med en salong ska
    /// aldrig märka att flera är möjliga.
    /// </summary>
    [Test]
    public async Task Without_a_branch_the_deployment_serves_its_own_clinic_as_before()
    {
        using var response = await _client!.GetAsync(
            "/api/public/booking/employees?serviceId=" + _serviceId);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }
}
