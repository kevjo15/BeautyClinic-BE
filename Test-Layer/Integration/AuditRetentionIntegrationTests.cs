using System.Net;
using System.Net.Http.Json;
using Application_Layer.Commands.AuditCommands.PurgeExpiredAuditEvents;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

/// <summary>
/// ADR 0011 lämnade två frågor öppna: hur länge raderna sparas och vem som får
/// läsa dem. Testerna skyddar svaren — särskilt att loggen aldrig visar en annan
/// kliniks händelser, och att gallringen bara tar det som gått ut.
/// </summary>
public sealed partial class ConversationTransportIntegrationTests
{
    private const string AuditUrl = "/api/admin/organization/audit";

    [Test]
    public async Task Only_an_organization_administrator_may_read_the_audit_log()
    {
        var client = _client!;
        var adminToken = await GenerateAccessTokenAsync("admin@elsabeauty.se");

        using var anonymous = await client.GetAsync(AuditUrl);

        using var customerRequest = AuthorizedRequest(HttpMethod.Get, AuditUrl, _customerToken);
        using var customer = await client.SendAsync(customerRequest);

        using var employeeRequest = AuthorizedRequest(HttpMethod.Get, AuditUrl, _employeeToken);
        using var employee = await client.SendAsync(employeeRequest);

        using var adminRequest = AuthorizedRequest(HttpMethod.Get, AuditUrl, adminToken);
        using var admin = await client.SendAsync(adminRequest);

        Assert.Multiple(() =>
        {
            Assert.That(anonymous.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(customer.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(employee.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden),
                "En medarbetare administrerar inte organisationen och ska inte se loggen.");
            Assert.That(admin.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    /// <summary>
    /// Det farligaste felet vore att en klinik såg en annans händelser.
    /// </summary>
    [Test]
    public async Task The_log_never_shows_another_clinics_events_or_the_platforms_own()
    {
        var client = _client!;
        var adminToken = await GenerateAccessTokenAsync("admin@elsabeauty.se");
        var foreignTarget = $"foreign-{Guid.NewGuid():N}";
        var platformTarget = $"platform-{Guid.NewGuid():N}";

        using (var arrangeScope = _factory!.Services.CreateScope())
        {
            var database = arrangeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            database.AuditEvents.AddRange(
                new AuditEventModel
                {
                    Id = Guid.NewGuid(),
                    ActorType = AuditActorType.User,
                    ActorId = "someone-else",
                    TenantId = Guid.NewGuid(),
                    OrganizationId = Guid.NewGuid(),
                    Action = AuditActions.BookingCreated,
                    TargetType = AuditTargetTypes.Booking,
                    TargetId = foreignTarget,
                    Outcome = AuditOutcome.Success,
                    OccurredAtUtc = DateTime.UtcNow,
                },
                new AuditEventModel
                {
                    Id = Guid.NewGuid(),
                    ActorType = AuditActorType.System,
                    // Plattformens egna händelser tillhör ingen klinik.
                    TenantId = null,
                    OrganizationId = null,
                    Action = AuditActions.AccountAnonymized,
                    TargetType = AuditTargetTypes.ApplicationUser,
                    TargetId = platformTarget,
                    Outcome = AuditOutcome.Success,
                    OccurredAtUtc = DateTime.UtcNow,
                });
            await database.SaveChangesAsync();
        }

        using var request = AuthorizedRequest(
            HttpMethod.Get, $"{AuditUrl}?pageSize=100", adminToken);
        using var response = await client.SendAsync(request);
        var page = await response.Content.ReadFromJsonAsync<AuditLogPageDTO>();
        var targets = page!.Entries.Select(entry => entry.TargetId).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(targets, Does.Not.Contain(foreignTarget));
            Assert.That(targets, Does.Not.Contain(platformTarget));
            Assert.That(page.Entries, Is.Not.Empty, "Den egna klinikens rader ska synas.");
        });
    }

    /// <summary>
    /// Att läsa bevisningen är i sig känsligt och måste lämna ett spår.
    /// </summary>
    [Test]
    public async Task Reading_the_log_is_itself_recorded()
    {
        var client = _client!;
        var adminToken = await GenerateAccessTokenAsync("admin@elsabeauty.se");

        using var request = AuthorizedRequest(HttpMethod.Get, AuditUrl, adminToken);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();

        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var readRows = await database.AuditEvents
            .AsNoTracking()
            .Where(row => row.Action == AuditActions.AuditLogRead)
            .ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(readRows, Is.Not.Empty);

            // Anteckningen får bära avsikten, aldrig innehållet den läste.
            foreach (var row in readRows)
            {
                Assert.That(row.Metadata ?? string.Empty, Does.Not.Contain("@"));
                Assert.That(row.TenantId, Is.EqualTo(_clinic.TenantId));
            }
        });
    }

    /// <summary>
    /// Gallringen ska ta det som gått ut och ingenting annat. En finansiell rad
    /// sparas i sju år och får inte försvinna med de operativa.
    /// </summary>
    [Test]
    public async Task Retention_removes_expired_rows_and_keeps_everything_else()
    {
        var operationalExpired = $"op-old-{Guid.NewGuid():N}";
        var operationalFresh = $"op-new-{Guid.NewGuid():N}";
        var financialOld = $"fin-old-{Guid.NewGuid():N}";

        using (var arrangeScope = _factory!.Services.CreateScope())
        {
            var database = arrangeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            database.AuditEvents.AddRange(
                Row(AuditActions.BookingCreated, operationalExpired,
                    DateTime.UtcNow - AuditRetentionPolicy.Operational.Add(TimeSpan.FromDays(1))),
                Row(AuditActions.BookingCreated, operationalFresh,
                    DateTime.UtcNow - TimeSpan.FromDays(30)),
                // Två år gammal, men finansiell — sparas i sju.
                Row(AuditActions.BookingMarkedNoShow, financialOld,
                    DateTime.UtcNow - TimeSpan.FromDays(365 * 2)));
            await database.SaveChangesAsync();
        }

        using (var runScope = _factory.Services.CreateScope())
        {
            var mediator = runScope.ServiceProvider.GetRequiredService<IMediator>();
            var result = await mediator.Send(new PurgeExpiredAuditEventsCommand());
            Assert.That(result.Successful, Is.True, result.Error);
        }

        using var verifyScope = _factory.Services.CreateScope();
        var verification = verifyScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var remaining = await verification.AuditEvents
            .AsNoTracking()
            .Where(row =>
                row.TargetId == operationalExpired ||
                row.TargetId == operationalFresh ||
                row.TargetId == financialOld)
            .Select(row => row.TargetId)
            .ToListAsync();

        var purgeRecords = await verification.AuditEvents
            .AsNoTracking()
            .Where(row => row.Action == AuditActions.AuditLogPurged)
            .ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(remaining, Does.Not.Contain(operationalExpired));
            Assert.That(remaining, Does.Contain(operationalFresh));
            Assert.That(remaining, Does.Contain(financialOld),
                "Finansiella händelser sparas i sju år och får inte gallras med de operativa.");

            // Utan den här raden går en gallrad logg inte att skilja från en tom.
            Assert.That(purgeRecords, Is.Not.Empty);
            foreach (var record in purgeRecords)
            {
                Assert.That(record.Metadata ?? string.Empty, Does.Not.Contain("@"));
            }
        });
    }

    [Test]
    public async Task Retained_financial_rows_cannot_starve_expired_operational_rows()
    {
        var expired = $"starvation-{Guid.NewGuid():N}";
        var retained = $"retained-{Guid.NewGuid():N}";
        using (var arrange = _factory!.Services.CreateScope())
        {
            var db = arrange.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            db.AuditEvents.AddRange(Enumerable.Range(0, 10).Select(index =>
                Row(AuditActions.BookingPaymentAutoRefunded, retained, DateTime.UtcNow.AddYears(-3))));
            db.AuditEvents.Add(Row(AuditActions.BookingCreated, expired,
                DateTime.UtcNow - AuditRetentionPolicy.Operational - TimeSpan.FromDays(1)));
            await db.SaveChangesAsync();
        }
        using (var execute = CreateScopedClinicScope())
            await execute.ServiceProvider.GetRequiredService<IMediator>().Send(new PurgeExpiredAuditEventsCommand(MaxRows: 1));
        using var verify = _factory!.Services.CreateScope();
        var database = verify.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        Assert.That(await database.AuditEvents.AnyAsync(row => row.TargetId == expired), Is.False);
        Assert.That(await database.AuditEvents.CountAsync(row => row.TargetId == retained), Is.EqualTo(10));
    }

    private AuditEventModel Row(string action, string targetId, DateTime occurredAtUtc) => new()
    {
        Id = Guid.NewGuid(),
        ActorType = AuditActorType.System,
        TenantId = _clinic.TenantId,
        OrganizationId = _clinic.OrganizationId,
        Action = action,
        TargetType = AuditTargetTypes.Booking,
        TargetId = targetId,
        Outcome = AuditOutcome.Success,
        OccurredAtUtc = occurredAtUtc,
    };
}
