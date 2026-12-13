using Infrastructure_Layer.Tenancy;
using Microsoft.Extensions.Configuration;

namespace Test_Layer.TenancyTests;

/// <summary>
/// ADR 0023: driftsättningen tillhör en klinik som kommer från konfiguration.
/// Saknas den ska starten avbrytas — en instans som startar utan att veta
/// vilken klinik den är svarar fel i stället för att inte svara alls.
/// </summary>
public sealed class DeploymentScopeOptionsTests
{
    [Test]
    public void Missing_clinic_configuration_stops_the_deployment_from_starting()
    {
        Assert.Multiple(() =>
        {
            Assert.Throws<InvalidOperationException>(() => Load(new Dictionary<string, string?>()));
            Assert.Throws<InvalidOperationException>(() => Load(new Dictionary<string, string?>
            {
                ["Deployment:TenantSlug"] = "a-clinic",
            }));
            Assert.Throws<InvalidOperationException>(() => Load(new Dictionary<string, string?>
            {
                ["Deployment:TenantSlug"] = "a-clinic",
                ["Deployment:OrganizationSlug"] = "   ",
            }));
        });
    }

    [Test]
    public void Configured_clinic_is_normalized_so_casing_cannot_split_a_deployment()
    {
        var options = Load(new Dictionary<string, string?>
        {
            ["Deployment:TenantSlug"] = "  A-Clinic ",
            ["Deployment:OrganizationSlug"] = "A-Clinic",
            ["Deployment:OrganizationName"] = "A Clinic",
        });

        Assert.Multiple(() =>
        {
            Assert.That(options.TenantSlug, Is.EqualTo("a-clinic"));
            Assert.That(options.OrganizationSlug, Is.EqualTo("a-clinic"));
            Assert.That(options.OrganizationName, Is.EqualTo("A Clinic"));
        });
    }

    private static DeploymentScopeOptions Load(Dictionary<string, string?> values) =>
        DeploymentScopeOptions.Load(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build());
}
