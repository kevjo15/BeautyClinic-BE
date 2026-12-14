using System.Net.Http.Json;
using System.Text.Json;
using Application_Layer.Commands.WorkDayCommands.SetWorkDays;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

/// <summary>
/// En medarbetare som hör till flera salonger.
///
/// <para>Unikindexet <c>IX_EmployeeWorkDays_EmployeeId_Date</c> säger att en
/// person har högst en arbetsdag per datum: hon kan inte vara på två salonger
/// samtidigt. Repositoryt filtrerade ändå på plats både vid läsning och
/// ersättning, så koden trodde att arbetsdagar hörde till en plats medan
/// databasen trodde motsatsen.</para>
///
/// <para>Följden var en kraschande sida: salongen visade noll arbetsdagar
/// trots att personen var schemalagd, och nästa fyllning bröt mot indexet.</para>
/// </summary>
public sealed partial class ConversationTransportIntegrationTests
{
    [Test]
    public async Task Scheduling_someone_at_a_second_salon_moves_the_day_instead_of_failing()
    {
        var date = DateTime.Now.AddDays(240).Date;
        var secondLocationId = await CreateSecondLocationWithStaffAsync();

        await SetWorkDayAsync(_clinic.LocationId, date, "09:00:00", "17:00:00");
        await SetWorkDayAsync(secondLocationId, date, "10:00:00", "15:00:00");

        using var verifyScope = _factory!.Services.CreateScope();
        var database = verifyScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var rows = await database.EmployeeWorkDays
            .AsNoTracking()
            .Where(day => day.EmployeeId == _employeeId && day.Date == DateOnly.FromDateTime(date))
            .ToListAsync();

        Assert.Multiple(() =>
        {
            // Dagen flyttas, den dubbleras inte. Två rader hade betytt att båda
            // salongerna kunde boka samma person samma timme.
            Assert.That(rows, Has.Count.EqualTo(1));
            Assert.That(rows[0].LocationId, Is.EqualTo(secondLocationId));
            Assert.That(rows[0].StartTime, Is.EqualTo(new TimeSpan(10, 0, 0)));
        });
    }

    /// <summary>
    /// Läsningen får inte heller vara platsfiltrerad: en salong som visar noll
    /// dagar för någon som faktiskt är schemalagd inbjuder till att fylla på
    /// nytt, vilket var precis vad som kraschade.
    /// </summary>
    [Test]
    public async Task A_second_salon_can_see_that_the_person_already_has_hours()
    {
        var date = DateTime.Now.AddDays(250).Date;
        var secondLocationId = await CreateSecondLocationWithStaffAsync();

        await SetWorkDayAsync(_clinic.LocationId, date, "09:00:00", "17:00:00");

        using var scope = CreateScopeAt(secondLocationId);
        var workDays = scope.ServiceProvider.GetRequiredService<IEmployeeWorkDayRepository>();
        var seenForScheduling = await workDays.GetAcrossLocationsForSchedulingAsync(
            _employeeId, DateOnly.FromDateTime(date), DateOnly.FromDateTime(date));

        // Bokningsvägen ska däremot INTE se dagen: hon arbetar inte här den
        // dagen, och båda salongerna får aldrig kunna boka samma person.
        var seenForBooking = await workDays.GetByEmployeeAndRangeAsync(
            _employeeId, DateOnly.FromDateTime(date), DateOnly.FromDateTime(date));

        Assert.Multiple(() =>
        {
            Assert.That(seenForScheduling, Has.Count.EqualTo(1),
                "Den som schemalägger måste se att personen redan har timmar den dagen.");
            Assert.That(seenForBooking, Is.Empty,
                "Arbetstid på en annan salong får aldrig göra personen bokningsbar här.");

            // Utan namnet och flaggan ser dagen ut som en dag här, och den som
            // schemalägger flyttar den utan att veta varifrån.
            Assert.That(seenForScheduling[0].IsAtCurrentLocation, Is.False,
                "Dagen ligger på en annan salong och får inte utges för att vara vår.");
            Assert.That(seenForScheduling[0].LocationName, Is.Not.Empty,
                "Salongen dagen ligger på måste kunna namnges för den som schemalägger.");
        });
    }

    /// <summary>
    /// Repositorytestet ovan bevisar att salongen kan namnges. Det bevisar inte
    /// att namnet når webbläsaren — mellan dem ligger handlerns mappning och
    /// serialiseringen, och schemavyns egna tester använder fixturer. En
    /// felmappning där hade sett grön ut i båda ändarna medan gränssnittet
    /// tyst visade varje dag som sin egen.
    /// </summary>
    [Test]
    public async Task The_schedule_read_carries_the_salon_all_the_way_to_the_browser()
    {
        var client = _client!;
        var adminToken = await GenerateAccessTokenAsync("admin@elsabeauty.se");
        var date = DateTime.Now.AddDays(260).Date;
        var secondLocationId = await CreateSecondLocationWithStaffAsync();

        // Dagen läggs på den andra salongen. Anropet nedan görs i huvudsalongens
        // scope, så servern ska svara att dagen INTE ligger här.
        await SetWorkDayAsync(secondLocationId, date, "09:00:00", "17:00:00");

        var day = date.ToString("yyyy-MM-dd");
        using var request = AuthorizedRequest(
            HttpMethod.Get, $"/api/workdays/{_employeeId}?from={day}&to={day}", adminToken);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();

        // Läses som rå JSON: det är fältnamnen på tråden gränssnittet läser,
        // inte C#-typen, som avgör om skärmen får veta något.
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        var entry = payload.EnumerateArray().Single();

        Assert.Multiple(() =>
        {
            Assert.That(entry.GetProperty("locationName").GetString(), Is.Not.Empty,
                "Utan namnet kan skärmen inte säga vilken salong dagen tillhör.");
            Assert.That(entry.GetProperty("isAtCurrentLocation").GetBoolean(), Is.False,
                "Dagen ligger på den andra salongen. Säger servern motsatsen flyttar "
                + "den som schemalägger dagen utan att veta om det.");
        });
    }

    private async Task SetWorkDayAsync(Guid locationId, DateTime date, string start, string end)
    {
        using var scope = CreateScopeAt(locationId);
        var mediator = scope.ServiceProvider.GetRequiredService<MediatR.IMediator>();
        var result = await mediator.Send(new SetWorkDaysCommand
        {
            EmployeeId = _employeeId,
            Dto = new SetWorkDaysDTO
            {
                From = date.ToString("yyyy-MM-dd"),
                To = date.ToString("yyyy-MM-dd"),
                WorkDays =
                [
                    new EmployeeWorkDayDTO
                    {
                        Date = date.ToString("yyyy-MM-dd"),
                        StartTime = start,
                        EndTime = end,
                    },
                ],
            },
        });

        Assert.That(result.Successful, Is.True, result.Error);
    }

    private IServiceScope CreateScopeAt(Guid locationId)
    {
        var scope = _factory!.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IBusinessScopeInitializer>().Initialize(
            new ResolvedBusinessScope(
                _clinic.TenantId,
                _clinic.OrganizationId,
                locationId,
                UserId: null,
                TenantRole: TenantMembershipRole.Owner,
                OrganizationRole: null,
                LocationRole: null));
        return scope;
    }

    /// <summary>
    /// En andra salong i samma organisation, med samma medarbetare
    /// kopplad — den situation som utlöste kraschen.
    /// </summary>
    private async Task<Guid> CreateSecondLocationWithStaffAsync()
    {
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();

        var existing = await database.Locations
            .FirstOrDefaultAsync(location =>
                location.OrganizationId == _clinic.OrganizationId &&
                location.Slug == "andra-salongen");
        if (existing is not null)
        {
            return existing.Id;
        }

        var locationId = Guid.NewGuid();
        database.Locations.Add(new LocationModel
        {
            Id = locationId,
            TenantId = _clinic.TenantId,
            OrganizationId = _clinic.OrganizationId,
            Name = "Andra salongen",
            Slug = "andra-salongen",
            TimeZoneId = "Europe/Stockholm",
            AddressLine1 = "Andra gatan 2",
            PostalCode = "411 19",
            City = "Göteborg",
            CountryCode = "SE",
            // Medvetet inte publicerad: en publik plats hamnar i klinikens
            // publika profil och fick ett annat test att räkna fel.
            IsPublic = false,
            IsDefault = false,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        });
        database.LocationMemberships.Add(new LocationMembershipModel
        {
            Id = Guid.NewGuid(),
            TenantId = _clinic.TenantId,
            OrganizationId = _clinic.OrganizationId,
            LocationId = locationId,
            UserId = _employeeId,
            Role = LocationMembershipRole.Employee,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        });
        await database.SaveChangesAsync();

        return locationId;
    }
}
