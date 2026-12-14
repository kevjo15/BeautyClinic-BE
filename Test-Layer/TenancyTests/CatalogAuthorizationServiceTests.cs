using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;

namespace Test_Layer.TenancyTests;

public sealed class CatalogAuthorizationServiceTests
{
    [TestCase(TenantMembershipRole.Owner)]
    [TestCase(TenantMembershipRole.Administrator)]
    public void Tenant_administrator_roles_can_manage_catalog(TenantMembershipRole tenantRole)
    {
        var service = CreateService(tenantRole, organizationRole: null, locationRole: null);

        Assert.DoesNotThrow(service.EnsureCanManageCatalog);
    }

    [Test]
    public void Organization_administrator_can_manage_catalog()
    {
        var service = CreateService(
            tenantRole: null,
            OrganizationMembershipRole.Administrator,
            locationRole: null);

        Assert.DoesNotThrow(service.EnsureCanManageCatalog);
    }

    [Test]
    public void Location_membership_without_clinic_administration_cannot_manage_catalog()
    {
        var service = CreateService(
            tenantRole: null,
            organizationRole: null,
            LocationMembershipRole.Employee);

        Assert.Throws<BusinessAccessDeniedException>(service.EnsureCanManageCatalog);
    }

    [Test]
    public void User_without_membership_cannot_manage_catalog()
    {
        var service = CreateService(
            tenantRole: null,
            organizationRole: null,
            locationRole: null);

        Assert.Throws<BusinessAccessDeniedException>(service.EnsureCanManageCatalog);
    }

    private static CatalogAuthorizationService CreateService(
        TenantMembershipRole? tenantRole,
        OrganizationMembershipRole? organizationRole,
        LocationMembershipRole? locationRole)
    {
        var scope = new ResolvedBusinessScope(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid().ToString(),
            tenantRole,
            organizationRole,
            locationRole);
        return new CatalogAuthorizationService(new StubScopeAccessor(scope));
    }

    private sealed class StubScopeAccessor : IBusinessScopeAccessor
    {
        public StubScopeAccessor(ResolvedBusinessScope current)
        {
            Current = current;
        }

        public ResolvedBusinessScope Current { get; }
    }
}
