using Application_Layer.Common;
using Application_Layer.Interfaces;
using Application_Layer.Queries.UserQueries.GetMyBusinessContext;
using Domain_Layer.Models.SaaS;
using FakeItEasy;

namespace Test_Layer.TenancyTests;

public sealed class BusinessContextQueryTests
{
    [Test]
    public async Task Query_projects_only_the_exact_server_resolved_scope_and_roles()
    {
        var scope = new ResolvedBusinessScope(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid().ToString(),
            TenantMembershipRole.Owner,
            OrganizationMembershipRole.Administrator,
            LocationMembershipRole.Employee);
        var reader = A.Fake<IBusinessContextReader>();
        A.CallTo(() => reader.GetActiveHierarchyAsync(
                A<BusinessScopeCoordinates>.That.Matches(coordinates =>
                    coordinates.TenantId == scope.TenantId &&
                    coordinates.OrganizationId == scope.OrganizationId &&
                    coordinates.LocationId == scope.LocationId),
                A<CancellationToken>._))
            .Returns(new BusinessHierarchySnapshot(
                scope.TenantId,
                "Tenant name",
                "tenant-slug",
                scope.OrganizationId,
                "Organization name",
                "organization-slug",
                scope.LocationId,
                "Location name",
                "location-slug",
                "Europe/Stockholm"));
        var handler = new GetMyBusinessContextQueryHandler(
            new StubScopeAccessor(scope),
            reader);

        var result = await handler.Handle(
            new GetMyBusinessContextQuery(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Tenant.Id, Is.EqualTo(scope.TenantId));
            Assert.That(result.Tenant.Name, Is.EqualTo("Tenant name"));
            Assert.That(result.Organization.Id, Is.EqualTo(scope.OrganizationId));
            Assert.That(result.Location.Id, Is.EqualTo(scope.LocationId));
            Assert.That(result.Location.TimeZoneId, Is.EqualTo("Europe/Stockholm"));
            Assert.That(result.Memberships.TenantRole, Is.EqualTo("Owner"));
            Assert.That(result.Memberships.OrganizationRole, Is.EqualTo("Administrator"));
            Assert.That(result.Memberships.LocationRole, Is.EqualTo("Employee"));
        });
    }

    [Test]
    public void Query_fails_closed_when_the_resolved_hierarchy_is_no_longer_active()
    {
        var scope = new ResolvedBusinessScope(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid().ToString(),
            null,
            null,
            null);
        var reader = A.Fake<IBusinessContextReader>();
        A.CallTo(() => reader.GetActiveHierarchyAsync(
                A<BusinessScopeCoordinates>._,
                A<CancellationToken>._))
            .Returns(Task.FromResult<BusinessHierarchySnapshot?>(null));
        var handler = new GetMyBusinessContextQueryHandler(
            new StubScopeAccessor(scope),
            reader);

        Assert.ThrowsAsync<BusinessScopeUnavailableException>(() =>
            handler.Handle(new GetMyBusinessContextQuery(), CancellationToken.None));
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
