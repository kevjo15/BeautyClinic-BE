using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Infrastructure_Layer.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Seeder = Infrastructure_Layer.DataSeeder.DataSeeder;

namespace Test_Layer.Integration;

[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class SeederPermissionsIntegrationTests
{
    [Test]
    public async Task Restart_does_not_promote_invited_staff_or_grant_unassigned_services()
    {
        var connection = Environment.GetEnvironmentVariable("ELSA_INTEGRATION_SQL");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Ignore("ELSA_INTEGRATION_SQL is required.");

        await using var factory = new ElsaBeautyWebApplicationFactory(connection!);
        using var client = factory.CreateClient();
        try
        {
            var admin = new ApplicationUser { UserName = "invited-admin@example.test" };
            var employee = new ApplicationUser { UserName = "invited-staff@example.test" };
            var serviceId = Guid.NewGuid();
            using (var setup = factory.Services.CreateScope())
            {
                var db = setup.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
                var users = setup.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var location = await db.Locations.SingleAsync(x => x.IsDefault);
                Assert.That((await users.CreateAsync(admin)).Succeeded, Is.True);
                Assert.That((await users.CreateAsync(employee)).Succeeded, Is.True);
                Assert.That((await users.AddToRoleAsync(admin, "Admin")).Succeeded, Is.True);
                Assert.That((await users.AddToRoleAsync(employee, "Employee")).Succeeded, Is.True);
                db.OrganizationMemberships.Add(new OrganizationMembershipModel
                {
                    Id = Guid.NewGuid(), TenantId = location.TenantId, OrganizationId = location.OrganizationId,
                    Role = OrganizationMembershipRole.Administrator, UserId = admin.Id, CreatedAt = DateTime.UtcNow
                });
                db.Services.Add(new ServiceModel
                {
                    Id = serviceId, TenantId = location.TenantId, OrganizationId = location.OrganizationId,
                    Name = "Requires separate approval", Duration = TimeSpan.FromMinutes(45), ImageUrl = ""
                });
                await db.SaveChangesAsync();
                Assert.That(await db.EmployeeServiceEligibilities.AnyAsync(), Is.True);
            }

            using (var restart = factory.Services.CreateScope())
                await restart.ServiceProvider.GetRequiredService<Seeder>().SeedAsync();

            using var check = factory.Services.CreateScope();
            var data = check.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            var owner = await data.TenantMemberships.AnyAsync(x => x.UserId == admin.Id);
            var staff = await data.LocationMemberships.AnyAsync(x => x.UserId == employee.Id || x.UserId == admin.Id);
            var granted = await data.EmployeeServiceEligibilities.AnyAsync(x => x.ServiceId == serviceId);
            Assert.Multiple(() =>
            {
                Assert.That(owner, Is.False, "A global role must not create tenant membership.");
                Assert.That(staff, Is.False, "Only explicitly assigned locations are allowed.");
                Assert.That(granted, Is.False, "New services require an explicit eligibility decision.");
            });
        }
        finally
        {
            await factory.DeleteDatabaseAsync();
        }
    }
}
