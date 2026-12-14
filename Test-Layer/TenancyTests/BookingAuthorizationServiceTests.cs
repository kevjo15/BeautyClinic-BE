using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;

namespace Test_Layer.TenancyTests;

public sealed class BookingAuthorizationServiceTests
{
    [TestCase(TenantMembershipRole.Owner)]
    [TestCase(TenantMembershipRole.Administrator)]
    public void Tenant_administrator_roles_can_manage_bookings_and_schedules(
        TenantMembershipRole tenantRole)
    {
        var employeeId = Guid.NewGuid().ToString();
        var service = CreateService(employeeId, tenantRole, null, null);

        Assert.Multiple(() =>
        {
            Assert.DoesNotThrow(service.EnsureCanManageBookings);
            Assert.DoesNotThrow(service.EnsureCanOperateReception);
            Assert.DoesNotThrow(() => service.EnsureCanManageSchedule(employeeId));
            Assert.DoesNotThrow(() => service.EnsureCanViewAbsence("another-employee"));
        });
    }

    [Test]
    public void Organization_administrator_can_manage_bookings_and_schedules()
    {
        var employeeId = Guid.NewGuid().ToString();
        var service = CreateService(
            employeeId,
            null,
            OrganizationMembershipRole.Administrator,
            null);

        Assert.Multiple(() =>
        {
            Assert.DoesNotThrow(service.EnsureCanManageBookings);
            Assert.DoesNotThrow(service.EnsureCanOperateReception);
            Assert.DoesNotThrow(() => service.EnsureCanManageSchedule(employeeId));
            Assert.DoesNotThrow(() => service.EnsureCanViewAbsence("another-employee"));
        });
    }

    [Test]
    public void Employee_can_manage_location_bookings_and_only_own_schedule()
    {
        var employeeId = Guid.NewGuid().ToString();
        var service = CreateService(employeeId, null, null, LocationMembershipRole.Employee);

        Assert.Multiple(() =>
        {
            Assert.DoesNotThrow(service.EnsureCanManageBookings);
            // Dagens besök är arbetsvyn för den som står i salongen, inte en
            // chefsfunktion — en ensam behandlare måste kunna checka in sin
            // egen kund.
            Assert.DoesNotThrow(service.EnsureCanOperateReception);
            Assert.DoesNotThrow(() => service.EnsureCanManageSchedule(employeeId));
            Assert.DoesNotThrow(() => service.EnsureCanViewAbsence(employeeId));
            Assert.Throws<BusinessAccessDeniedException>(
                () => service.EnsureCanManageSchedule(Guid.NewGuid().ToString()));
            Assert.Throws<BusinessAccessDeniedException>(
                () => service.EnsureCanViewAbsence(Guid.NewGuid().ToString()));
        });
    }

    [Test]
    public void User_without_membership_cannot_manage_bookings_or_schedules()
    {
        var employeeId = Guid.NewGuid().ToString();
        var service = CreateService(employeeId, null, null, null);

        Assert.Multiple(() =>
        {
            Assert.Throws<BusinessAccessDeniedException>(service.EnsureCanManageBookings);
            Assert.Throws<BusinessAccessDeniedException>(service.EnsureCanOperateReception);
            Assert.Throws<BusinessAccessDeniedException>(
                () => service.EnsureCanManageSchedule(employeeId));
            Assert.Throws<BusinessAccessDeniedException>(
                () => service.EnsureCanViewAbsence(employeeId));
        });
    }

    private static BookingAuthorizationService CreateService(
        string userId,
        TenantMembershipRole? tenantRole,
        OrganizationMembershipRole? organizationRole,
        LocationMembershipRole? locationRole)
    {
        var scope = new ResolvedBusinessScope(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            userId,
            tenantRole,
            organizationRole,
            locationRole);
        return new BookingAuthorizationService(new StubScopeAccessor(scope));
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
