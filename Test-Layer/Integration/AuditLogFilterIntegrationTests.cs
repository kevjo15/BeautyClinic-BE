using System.Net.Http.Json;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

/// <summary>
/// Datumfiltret i händelseloggen går över en gräns som inte syns i någon av
/// ändarna var för sig.
///
/// <para>Skärmen låter kliniken välja en <em>dag</em>, men loggen lagrar
/// <em>tidpunkter</em>. Klienten räknar därför om dagens början och slut i
/// klinikens egen tid till UTC-tidpunkter och skickar dem utan tidszonsmarkör,
/// eftersom <c>AuditEventReader</c> jämför råa värden och modellbindningens
/// <c>DateTimeKind</c> inte är given. Klientens omräkning är enhetstestad och
/// läsningen är integrationstestad — men <b>ingenting bevisade att de två möts
/// rätt</b>. Gjorde de inte det skulle filtret vara förskjutet med
/// tidszonsavståndet: händelser sent på kvällen försvann tyst ur en dag de
/// tillhör, och ingen som läser loggen kan se att det saknas rader.</para>
///
/// <para>Testet skickar exakt den sträng gränssnittet skickar och kräver att
/// kvällens händelse kommer med.</para>
/// </summary>
public sealed partial class ConversationTransportIntegrationTests
{
    // Klinikens egen tid. Skärmen räknar i webbläsarens zon; för den här
    // produkten är det salongens.
    private static readonly TimeZoneInfo ClinicZone =
        TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    /// <summary>
    /// Samma omräkning som `dayStart`/`dayEnd` i AuditLogViewer.tsx: dagens
    /// gräns i lokal tid uttryckt som UTC-tidpunkt, utan tidszonsmarkör.
    /// </summary>
    private static string LocalDayBoundaryAsSentByTheBrowser(DateTime localWallTime) =>
        TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(localWallTime, DateTimeKind.Unspecified), ClinicZone)
            .ToString("yyyy-MM-ddTHH:mm:ss");

    [Test]
    public async Task The_day_filter_keeps_an_event_late_in_the_clinics_evening()
    {
        var client = _client!;
        var adminToken = await GenerateAccessTokenAsync("admin@elsabeauty.se");

        // En dag långt fram som inget annat test rör, och ett eget mål att
        // känna igen: den här loggen delas med hela sviten.
        var day = new DateTime(2031, 7, 14);
        var eveningTarget = $"evening-{Guid.NewGuid():N}";
        var nextDayTarget = $"next-day-{Guid.NewGuid():N}";

        // 22:30 lokal tid är fallet som går sönder vid en tidszonsförskjutning:
        // i UTC ligger den redan på nästa dygn under sommartid.
        var eveningUtc = TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(day.AddHours(22).AddMinutes(30), DateTimeKind.Unspecified),
            ClinicZone);
        var nextDayUtc = TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(day.AddDays(1).AddHours(12), DateTimeKind.Unspecified),
            ClinicZone);

        using (var arrangeScope = _factory!.Services.CreateScope())
        {
            var database = arrangeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            database.AuditEvents.AddRange(
                AuditRowForThisClinic(eveningTarget, eveningUtc),
                AuditRowForThisClinic(nextDayTarget, nextDayUtc));
            await database.SaveChangesAsync();
        }

        var from = LocalDayBoundaryAsSentByTheBrowser(day);
        var to = LocalDayBoundaryAsSentByTheBrowser(day.AddHours(23).AddMinutes(59).AddSeconds(59));

        using var request = AuthorizedRequest(
            HttpMethod.Get, $"{AuditUrl}?from={from}&to={to}&pageSize=100", adminToken);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();

        var page = await response.Content.ReadFromJsonAsync<AuditLogPageDTO>();
        var targets = page!.Entries.Select(entry => entry.TargetId).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(targets, Does.Contain(eveningTarget),
                "En händelse 22:30 i klinikens tid tillhör den valda dagen. Saknas den "
                + "är filtret förskjutet med tidszonsavståndet och rader försvinner tyst.");
            Assert.That(targets, Does.Not.Contain(nextDayTarget),
                "Nästa dag hör inte till urvalet.");
        });
    }

    private AuditEventModel AuditRowForThisClinic(string targetId, DateTime occurredAtUtc) =>
        new()
        {
            Id = Guid.NewGuid(),
            ActorType = AuditActorType.System,
            TenantId = _clinic.TenantId,
            OrganizationId = _clinic.OrganizationId,
            Action = AuditActions.BookingCreated,
            TargetType = AuditTargetTypes.Booking,
            TargetId = targetId,
            Outcome = AuditOutcome.Success,
            OccurredAtUtc = occurredAtUtc,
        };
}
