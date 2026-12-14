using Infrastructure_Layer.Database;
using Infrastructure_Layer.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

/// <summary>
/// ADR 0023: att ställa upp en klinik ska vara en konfigurationsändring, inte en
/// kodändring. Testerna kör mot fixturens riktiga databas, som skapats av appens
/// egen startsekvens, eftersom det som måste hålla är unikindexen på slug och
/// IsDefault — de finns bara i databasen.
/// </summary>
public sealed partial class ConversationTransportIntegrationTests
{
    /// <summary>
    /// Kärnan i ADR 0023: en klinik som aldrig funnits i någon migration kommer
    /// upp enbart för att konfigurationen namnger den.
    /// </summary>
    [Test]
    public async Task An_unknown_clinic_is_provisioned_from_configuration_alone()
    {
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();

        var provisioned = await CreateProvisioner(
            database,
            tenantSlug: "joels-hundpensionat",
            organizationSlug: "joels-hundpensionat",
            tenantName: "Joels Hundpensionat",
            organizationName: "Joels Hundpensionat",
            firstLocationName: "Åre",
            timeZoneId: "Europe/Stockholm")
            .EnsureProvisionedAsync();

        database.ChangeTracker.Clear();
        var tenant = await database.Tenants.AsNoTracking()
            .SingleAsync(row => row.Id == provisioned.TenantId);
        var organization = await database.Organizations.AsNoTracking()
            .SingleAsync(row => row.Id == provisioned.OrganizationId);
        var location = await database.Locations.AsNoTracking()
            .SingleAsync(row => row.Id == provisioned.LocationId);

        Assert.Multiple(() =>
        {
            Assert.That(tenant.Slug, Is.EqualTo("joels-hundpensionat"));
            Assert.That(tenant.Name, Is.EqualTo("Joels Hundpensionat"));
            Assert.That(tenant.IsActive, Is.True);

            Assert.That(organization.TenantId, Is.EqualTo(tenant.Id));
            Assert.That(organization.Slug, Is.EqualTo("joels-hundpensionat"));
            Assert.That(organization.IsDefault, Is.True);

            Assert.That(location.TenantId, Is.EqualTo(tenant.Id));
            Assert.That(location.OrganizationId, Is.EqualTo(organization.Id));
            Assert.That(location.Name, Is.EqualTo("Åre"));
            Assert.That(location.TimeZoneId, Is.EqualTo("Europe/Stockholm"));
            Assert.That(location.IsDefault, Is.True);

            // En nyskapad plats saknar adress. Den får inte vara bokningsbar för
            // kunder förrän någon fyllt i den och publicerat den avsiktligt.
            Assert.That(location.IsPublic, Is.False);

            // Identiteterna kommer från databasen, aldrig från en konstant i koden.
            Assert.That(tenant.Id, Is.Not.EqualTo(_clinic.TenantId));
            Assert.That(organization.Id, Is.Not.EqualTo(_clinic.OrganizationId));
            Assert.That(location.Id, Is.Not.EqualTo(_clinic.LocationId));

            // Den egna kliniken rörs inte av att en annan ställs upp.
            Assert.That(provisioned.TenantId, Is.Not.EqualTo(_clinic.TenantId));
        });
    }

    /// <summary>
    /// Provisioneringen körs vid varje start. En omstart får varken skapa en
    /// andra klinik eller skriva om den som redan är i drift.
    /// </summary>
    [Test]
    public async Task Restarting_never_creates_a_second_clinic_and_never_rewrites_the_running_one()
    {
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();

        // Den här driftsättningens egen klinik finns redan — appen provisionerade
        // den vid start. En ny körning ska hitta exakt samma identiteter.
        var first = await CreateProvisioner(
            database,
            tenantSlug: "elsa-beauty",
            organizationSlug: "elsa-beauty",
            tenantName: "Elsa Beauty",
            organizationName: "Elsa Beauty",
            firstLocationName: "Huvudsalong",
            timeZoneId: "Europe/Stockholm")
            .EnsureProvisionedAsync();

        // Kliniken byter namn i drift, som en riktig kund gör i admin.
        var renamed = await database.Organizations.SingleAsync(row => row.Id == first.OrganizationId);
        var originalName = renamed.Name;
        renamed.Name = "Elsa Beauty Göteborg";
        await database.SaveChangesAsync();
        database.ChangeTracker.Clear();

        try
        {
            // Nästa start har fortfarande det gamla namnet i konfigurationen.
            var second = await CreateProvisioner(
                database,
                tenantSlug: "elsa-beauty",
                organizationSlug: "elsa-beauty",
                tenantName: "Elsa Beauty",
                organizationName: "Elsa Beauty",
                firstLocationName: "Huvudsalong",
                timeZoneId: "Europe/Stockholm")
                .EnsureProvisionedAsync();

            database.ChangeTracker.Clear();
            var tenantCount = await database.Tenants.CountAsync(row => row.Slug == "elsa-beauty");
            var organizationCount = await database.Organizations
                .CountAsync(row => row.Slug == "elsa-beauty");
            var defaultLocationCount = await database.Locations
                .CountAsync(row => row.OrganizationId == first.OrganizationId && row.IsDefault);
            var organization = await database.Organizations.AsNoTracking()
                .SingleAsync(row => row.Id == first.OrganizationId);

            Assert.Multiple(() =>
            {
                Assert.That(second, Is.EqualTo(first));
                Assert.That(first.TenantId, Is.EqualTo(_clinic.TenantId));
                Assert.That(tenantCount, Is.EqualTo(1));
                Assert.That(organizationCount, Is.EqualTo(1));
                Assert.That(defaultLocationCount, Is.EqualTo(1));

                // Konfigurationen får inte skriva tillbaka namnet kliniken ändrat.
                Assert.That(organization.Name, Is.EqualTo("Elsa Beauty Göteborg"));
            });
        }
        finally
        {
            var restore = await database.Organizations
                .SingleAsync(row => row.Id == first.OrganizationId);
            restore.Name = originalName;
            await database.SaveChangesAsync();
            database.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// En felstavad tidszon ska stoppa starten. Skulle den släppas igenom blir
    /// följden fel öppettider i stället för ett tydligt fel.
    /// </summary>
    [Test]
    public void An_unknown_time_zone_refuses_to_start()
    {
        var configuration = BuildDeploymentConfiguration(
            tenantSlug: "elsa-beauty",
            organizationSlug: "elsa-beauty",
            tenantName: null,
            organizationName: null,
            firstLocationName: null,
            timeZoneId: "Europe/Gothenburg");

        Assert.That(
            () => DeploymentScopeOptions.Load(configuration),
            Throws.InstanceOf<InvalidOperationException>()
                .With.Message.Contains("Europe/Gothenburg"));
    }

    /// <summary>
    /// En driftsättning utan klinik i konfigurationen ska vägra starta, precis
    /// som en utan signeringsnyckel.
    /// </summary>
    [Test]
    public void A_deployment_without_a_configured_clinic_refuses_to_start()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();

        Assert.That(
            () => DeploymentScopeOptions.Load(configuration),
            Throws.InstanceOf<InvalidOperationException>());
    }

    private static DeploymentProvisioner CreateProvisioner(
        ElsaBeautyDbContext database,
        string tenantSlug,
        string organizationSlug,
        string? tenantName,
        string? organizationName,
        string? firstLocationName,
        string timeZoneId)
    {
        var options = DeploymentScopeOptions.Load(BuildDeploymentConfiguration(
            tenantSlug,
            organizationSlug,
            tenantName,
            organizationName,
            firstLocationName,
            timeZoneId));

        return new DeploymentProvisioner(database, options);
    }

    private static IConfiguration BuildDeploymentConfiguration(
        string tenantSlug,
        string organizationSlug,
        string? tenantName,
        string? organizationName,
        string? firstLocationName,
        string timeZoneId)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Deployment:TenantSlug"] = tenantSlug,
                ["Deployment:OrganizationSlug"] = organizationSlug,
                ["Deployment:TenantName"] = tenantName,
                ["Deployment:OrganizationName"] = organizationName,
                ["Deployment:FirstLocationName"] = firstLocationName,
                ["Deployment:FirstLocationTimeZoneId"] = timeZoneId
            })
            .Build();
    }
}
