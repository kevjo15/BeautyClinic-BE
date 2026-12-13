using Microsoft.Extensions.Configuration;

namespace Infrastructure_Layer.Tenancy;

/// <summary>
/// ADR 0023: vilken klinik den här driftsättningen tillhör. Kommer från
/// konfiguration, aldrig från kod — en ny klinik ska stå upp genom att
/// konfigureras, inte genom att någon ändrar en GUID i en fil.
/// </summary>
public sealed class DeploymentScopeOptions
{
    public const string Section = "Deployment";

    public required string TenantSlug { get; init; }
    public required string OrganizationSlug { get; init; }

    /// <summary>Visningsnamn som används första gången kliniken skapas.</summary>
    public string? TenantName { get; init; }
    public string? OrganizationName { get; init; }
    public string? FirstLocationName { get; init; }

    /// <summary>
    /// Tidszon för den första platsen. Allt schemaläggande utgår från platsens
    /// lokala tid, så ett stavfel här skulle ge fel öppettider i stället för ett
    /// fel — därför valideras den vid start.
    /// </summary>
    public required string FirstLocationTimeZoneId { get; init; }

    /// <summary>
    /// Läser och validerar konfigurationen. En driftsättning utan klinik ska
    /// vägra starta, precis som en utan signeringsnyckel — annars startar den
    /// och svarar fel, vilket är värre än att inte starta alls.
    /// </summary>
    public static DeploymentScopeOptions Load(IConfiguration configuration)
    {
        var section = configuration.GetSection(Section);
        var tenantSlug = Normalize(section["TenantSlug"]);
        var organizationSlug = Normalize(section["OrganizationSlug"]);

        if (tenantSlug is null || organizationSlug is null)
        {
            throw new InvalidOperationException(
                $"{Section}:TenantSlug and {Section}:OrganizationSlug must be configured. " +
                "A deployment serves exactly one clinic and cannot resolve one without them.");
        }

        var timeZoneId = section["FirstLocationTimeZoneId"];
        timeZoneId = string.IsNullOrWhiteSpace(timeZoneId)
            ? DefaultTimeZoneId
            : timeZoneId.Trim();

        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (Exception exception)
            when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new InvalidOperationException(
                $"{Section}:FirstLocationTimeZoneId '{timeZoneId}' is not a known time zone.",
                exception);
        }

        return new DeploymentScopeOptions
        {
            TenantSlug = tenantSlug,
            OrganizationSlug = organizationSlug,
            TenantName = section["TenantName"],
            OrganizationName = section["OrganizationName"],
            FirstLocationName = section["FirstLocationName"],
            FirstLocationTimeZoneId = timeZoneId
        };
    }

    private const string DefaultTimeZoneId = "Europe/Stockholm";

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
}
