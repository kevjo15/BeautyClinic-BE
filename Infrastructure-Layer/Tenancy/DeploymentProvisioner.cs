using Application_Layer.Common;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Tenancy;

/// <summary>Den här driftsättningens klinik, som den finns i databasen.</summary>
public sealed record ProvisionedScope(Guid TenantId, Guid OrganizationId, Guid LocationId);

/// <summary>
/// ADR 0023: att ställa upp en klinik ska vara en konfigurationsändring, inte en
/// kodändring. Vid start skapas den konfigurerade tenanten, organisationen och
/// första platsen om de saknas.
///
/// Provisioneringen skapar bara det som fattas och rör aldrig en rad som redan
/// finns. En körning som "rättar" befintliga rader skulle skriva över en klinik
/// som är i drift varje gång någon startar om appen med fel konfiguration.
/// </summary>
public sealed class DeploymentProvisioner
{
    private readonly ElsaBeautyDbContext _database;
    private readonly DeploymentScopeOptions _deployment;

    public DeploymentProvisioner(
        ElsaBeautyDbContext database,
        DeploymentScopeOptions deployment)
    {
        _database = database;
        _deployment = deployment;
    }

    public async Task<ProvisionedScope> EnsureProvisionedAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await ProvisionAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Två instanser som startar samtidigt kan båda se en tom databas.
            // Unikindexen på slug och IsDefault gör att bara en vinner; förloraren
            // läser om i stället för att krascha driftsättningen.
            _database.ChangeTracker.Clear();
            return await ReadExistingAsync(cancellationToken)
                ?? throw new InvalidOperationException(
                    $"Provisioning of '{_deployment.TenantSlug}/{_deployment.OrganizationSlug}' " +
                    "failed and the clinic could not be read back.");
        }
    }

    private async Task<ProvisionedScope> ProvisionAsync(CancellationToken cancellationToken)
    {
        var existing = await ReadExistingAsync(cancellationToken);
        if (existing is not null)
        {
            return existing;
        }

        var createdAt = DateTime.UtcNow;

        var tenant = await _database.Tenants
            .SingleOrDefaultAsync(row => row.Slug == _deployment.TenantSlug, cancellationToken);

        if (tenant is null)
        {
            tenant = new TenantModel
            {
                Id = Guid.NewGuid(),
                Name = _deployment.TenantName ?? _deployment.TenantSlug,
                Slug = _deployment.TenantSlug,
                IsActive = true,
                CreatedAt = createdAt
            };

            _database.Tenants.Add(tenant);
            await _database.SaveChangesAsync(cancellationToken);
        }

        var organization = await _database.Organizations
            .SingleOrDefaultAsync(
                row => row.TenantId == tenant.Id && row.Slug == _deployment.OrganizationSlug,
                cancellationToken);

        if (organization is null)
        {
            // IsDefault har ett unikt filtrerat index per tenant. Är någon annan
            // redan standard får den vara det — vi skapar hellre en organisation
            // som inte är standard än kraschar starten.
            var hasDefaultOrganization = await _database.Organizations
                .AnyAsync(row => row.TenantId == tenant.Id && row.IsDefault, cancellationToken);

            organization = new OrganizationModel
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                Name = _deployment.OrganizationName ?? _deployment.OrganizationSlug,
                Slug = _deployment.OrganizationSlug,
                IsDefault = !hasDefaultOrganization,
                IsActive = true,
                CreatedAt = createdAt
            };

            _database.Organizations.Add(organization);
            await _database.SaveChangesAsync(cancellationToken);
        }

        var location = await _database.Locations
            .SingleOrDefaultAsync(
                row => row.OrganizationId == organization.Id && row.IsDefault,
                cancellationToken);

        if (location is null)
        {
            var name = _deployment.FirstLocationName ?? DefaultLocationName;

            location = new LocationModel
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                OrganizationId = organization.Id,
                Name = name,
                // Sluggen är platsens publika adress när kliniken växer till
                // flera filialer, så den härleds ur namnet direkt. En plats som
                // hette "default" hade blivit salong.se/default den dagen.
                Slug = await LocationSlug.ReserveAsync(
                    name,
                    (candidate, token) => _database.Locations.AnyAsync(
                        row => row.OrganizationId == organization.Id && row.Slug == candidate,
                        token),
                    cancellationToken),
                TimeZoneId = _deployment.FirstLocationTimeZoneId,
                // Platsen blir synlig för kunder först när adressen är ifylld och
                // någon aktivt publicerar den. En tom plats får aldrig gå att boka.
                IsPublic = false,
                IsDefault = true,
                IsActive = true,
                CreatedAt = createdAt
            };

            _database.Locations.Add(location);
            await _database.SaveChangesAsync(cancellationToken);
        }

        return new ProvisionedScope(tenant.Id, organization.Id, location.Id);
    }

    private async Task<ProvisionedScope?> ReadExistingAsync(CancellationToken cancellationToken)
    {
        return await _database.Locations
            .AsNoTracking()
            .Where(location =>
                location.Tenant.Slug == _deployment.TenantSlug &&
                location.Organization.Slug == _deployment.OrganizationSlug &&
                location.IsDefault)
            .Select(location => new ProvisionedScope(
                location.TenantId,
                location.OrganizationId,
                location.Id))
            .SingleOrDefaultAsync(cancellationToken);
    }

    internal const string DefaultLocationName = "Huvudsalong";
}
