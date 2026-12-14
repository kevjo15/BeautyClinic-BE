using Application_Layer.Interfaces;
using Application_Layer.Common;
using Application_Layer.Commands.UserCommands.DeleteMyAccount;
using Application_Layer.DTOs;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Infrastructure_Layer.Identity;
using Infrastructure_Layer.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Mvc.Testing;
using FakeItEasy;
using System.Net;
using System.Net.Http.Json;

namespace Test_Layer.Integration;

public sealed partial class ConversationTransportIntegrationTests
{
    /// <summary>
    /// Innan rollfältet fanns gav varje inbjudan Employee, och ingen väg i
    /// appen kunde göra en riktig person till klinikadministratör — kliniken
    /// var beroende av det seedade demokontot. Testet bevisar tre saker: att
    /// administratörsrollen ger medlemskap på organisationen och inte på en
    /// salong, att den gamla globala rollen följer med som brygga, och att en
    /// senare inbjudan med lägre roll inte sänker behörigheten.
    /// </summary>
    [Test]
    public async Task Invited_administrator_gets_organization_membership_and_is_never_downgraded()
    {
        var adminToken = await LoginAsync("admin@elsabeauty.se", "Password123!");
        var email = $"invited-admin-{Guid.NewGuid():N}@example.test";

        using (var inviteRequest = AuthorizedRequest(
            HttpMethod.Post,
            "/api/admin/organization/staff/invitations",
            adminToken))
        {
            inviteRequest.Content = JsonContent.Create(new
            {
                locationId = _clinic.LocationId,
                firstName = "Grace",
                lastName = "Hopper",
                email,
                role = nameof(StaffInvitationRole.OrganizationAdministrator),
            });
            using var inviteResponse = await _client!.SendAsync(inviteRequest);
            Assert.That(inviteResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        string userId;
        using (var scope = _factory!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(email)
                ?? throw new InvalidOperationException("Den inbjudna administratören skapades inte.");
            userId = user.Id;

            var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            var organizationMembership = await database.OrganizationMemberships.SingleOrDefaultAsync(
                membership =>
                    membership.OrganizationId == _clinic.OrganizationId &&
                    membership.UserId == userId);
            var locationMembership = await database.LocationMemberships.SingleOrDefaultAsync(
                membership => membership.UserId == userId);

            Assert.Multiple(async () =>
            {
                Assert.That(organizationMembership, Is.Not.Null,
                    "administratören fick inget medlemskap på organisationen");
                Assert.That(organizationMembership!.Role,
                    Is.EqualTo(OrganizationMembershipRole.Administrator));
                Assert.That(organizationMembership.IsActive, Is.True);
                // Administratören är ofta också behandlare. Utan salongs-
                // medlemskapet gick hon inte att schemalägga eller boka.
                Assert.That(locationMembership, Is.Not.Null,
                    "administratören fick inget medlemskap på salongen");
                Assert.That(locationMembership!.Role,
                    Is.EqualTo(LocationMembershipRole.Employee));
                // Bryggan: utan den globala rollen når hon inte de endpoints
                // som ännu inte flyttats till medlemskapskontroll.
                Assert.That(await userManager.IsInRoleAsync(user, "Admin"), Is.True);
            });
        }

        // Samma person bjuds in igen, nu som medarbetare. Det får inte ta bort
        // administratörsbehörigheten — ett inbjudningsformulär ska inte kunna
        // användas för att tyst nedgradera en kollega.
        using (var downgradeRequest = AuthorizedRequest(
            HttpMethod.Post,
            "/api/admin/organization/staff/invitations",
            adminToken))
        {
            downgradeRequest.Content = JsonContent.Create(new
            {
                locationId = _clinic.LocationId,
                firstName = "Grace",
                lastName = "Hopper",
                email,
                role = nameof(StaffInvitationRole.Employee),
            });
            using var downgradeResponse = await _client!.SendAsync(downgradeRequest);
            Assert.That(downgradeResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            var stillAdministrator = await database.OrganizationMemberships.SingleAsync(
                membership =>
                    membership.OrganizationId == _clinic.OrganizationId &&
                    membership.UserId == userId);

            Assert.Multiple(() =>
            {
                Assert.That(stillAdministrator.Role,
                    Is.EqualTo(OrganizationMembershipRole.Administrator));
                Assert.That(stillAdministrator.IsActive, Is.True);
            });
        }
    }

    [Test]
    public async Task Public_profile_requires_exact_slugs_and_hides_incomplete_public_locations()
    {
        using var arrangeScope = _factory!.Services.CreateScope();
        var database = arrangeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var location = await database.Locations.SingleAsync(
            item => item.Id == _clinic.LocationId);
        var original = new
        {
            location.IsPublic,
            location.AddressLine1,
            location.PostalCode,
            location.City,
            location.CountryCode,
        };

        try
        {
            location.IsPublic = true;
            location.AddressLine1 = null;
            location.PostalCode = null;
            location.City = null;
            location.CountryCode = null;
            await database.SaveChangesAsync();

            using var incompleteResponse = await _client!.GetAsync(
                "/api/public/tenants/elsa-beauty/organizations/elsa-beauty/profile");
            var incomplete = await incompleteResponse.Content
                .ReadFromJsonAsync<PublicOrganizationProfileDTO>();

            location.AddressLine1 = "Testgatan 1";
            location.PostalCode = "111 22";
            location.City = "Stockholm";
            location.CountryCode = "SE";
            await database.SaveChangesAsync();

            using var completeResponse = await _client.GetAsync(
                "/api/public/tenants/elsa-beauty/organizations/elsa-beauty/profile");
            var complete = await completeResponse.Content
                .ReadFromJsonAsync<PublicOrganizationProfileDTO>();
            using var wrongTenantResponse = await _client.GetAsync(
                "/api/public/tenants/wrong/organizations/elsa-beauty/profile");

            Assert.Multiple(() =>
            {
                Assert.That(incompleteResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(incomplete!.Locations, Is.Empty);
                Assert.That(completeResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(complete!.Locations, Has.Count.EqualTo(1));
                Assert.That(complete.Locations[0].AddressLine1, Is.EqualTo("Testgatan 1"));
                Assert.That(wrongTenantResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            });
        }
        finally
        {
            location.IsPublic = original.IsPublic;
            location.AddressLine1 = original.AddressLine1;
            location.PostalCode = original.PostalCode;
            location.City = original.City;
            location.CountryCode = original.CountryCode;
            await database.SaveChangesAsync();
        }
    }

    [Test]
    public async Task Business_context_endpoint_returns_only_the_server_resolved_Elsa_scope()
    {
        using var anonymousResponse = await _client!.GetAsync("/api/me/business-context");

        var adminToken = await LoginAsync("admin@elsabeauty.se", "Password123!");
        using var adminRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/me/business-context",
            adminToken);
        using var adminResponse = await _client.SendAsync(adminRequest);
        var adminContext = await adminResponse.Content.ReadFromJsonAsync<BusinessContextDTO>();

        using var employeeRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/me/business-context",
            _employeeToken);
        using var employeeResponse = await _client.SendAsync(employeeRequest);
        var employeeContext = await employeeResponse.Content.ReadFromJsonAsync<BusinessContextDTO>();

        using var customerRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/me/business-context",
            _customerToken);
        using var customerResponse = await _client.SendAsync(customerRequest);
        var customerContext = await customerResponse.Content.ReadFromJsonAsync<BusinessContextDTO>();

        Assert.Multiple(() =>
        {
            Assert.That(anonymousResponse.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(adminResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(adminContext, Is.Not.Null);
            Assert.That(adminContext!.Tenant.Id, Is.EqualTo(_clinic.TenantId));
            Assert.That(adminContext.Tenant.Name, Is.EqualTo("Elsa Beauty"));
            Assert.That(adminContext.Organization.Id, Is.EqualTo(_clinic.OrganizationId));
            Assert.That(adminContext.Organization.Name, Is.EqualTo("Elsa Beauty"));
            Assert.That(adminContext.Location.Id, Is.EqualTo(_clinic.LocationId));
            Assert.That(adminContext.Location.Name, Is.EqualTo("Huvudsalong"));
            Assert.That(adminContext.Location.TimeZoneId, Is.EqualTo("Europe/Stockholm"));
            Assert.That(adminContext.Memberships.TenantRole, Is.EqualTo("Owner"));
            Assert.That(adminContext.Memberships.OrganizationRole, Is.EqualTo("Administrator"));
            Assert.That(adminContext.Memberships.LocationRole, Is.EqualTo("Employee"));

            Assert.That(employeeResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(employeeContext!.Memberships.TenantRole, Is.Null);
            Assert.That(employeeContext.Memberships.OrganizationRole, Is.Null);
            Assert.That(employeeContext.Memberships.LocationRole, Is.EqualTo("Employee"));

            Assert.That(customerResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(customerContext!.Memberships.TenantRole, Is.Null);
            Assert.That(customerContext.Memberships.OrganizationRole, Is.Null);
            Assert.That(customerContext.Memberships.LocationRole, Is.Null);
        });
    }

    [Test]
    public async Task Organization_admin_can_create_location_and_place_existing_staff_without_cross_tenant_injection()
    {
        var adminToken = await LoginAsync("admin@elsabeauty.se", "Password123!");
        var suffix = Guid.NewGuid().ToString("N");
        Guid foreignLocationId;
        string foreignEmployeeId;

        using (var arrangeScope = _factory!.Services.CreateScope())
        {
            var database = arrangeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            var userManager = arrangeScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var foreignTenant = new TenantModel
            {
                Id = Guid.NewGuid(),
                Name = "Foreign tenant",
                Slug = $"foreign-tenant-{suffix}",
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
            };
            var foreignOrganization = new OrganizationModel
            {
                Id = Guid.NewGuid(),
                TenantId = foreignTenant.Id,
                Name = "Foreign organization",
                Slug = $"foreign-org-{suffix}",
                IsDefault = true,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
            };
            var foreignLocation = new LocationModel
            {
                Id = Guid.NewGuid(),
                TenantId = foreignTenant.Id,
                OrganizationId = foreignOrganization.Id,
                Name = "Foreign location",
                Slug = $"foreign-location-{suffix}",
                TimeZoneId = "Europe/Stockholm",
                IsDefault = true,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
            };
            var foreignUser = new ApplicationUser
            {
                UserName = $"foreign-{suffix}@example.test",
                Email = $"foreign-{suffix}@example.test",
                EmailConfirmed = true,
                FirstName = "Foreign",
                LastName = "Employee",
            };
            var userResult = await userManager.CreateAsync(foreignUser, "Integration123!");
            Assert.That(userResult.Succeeded, Is.True);
            database.AddRange(foreignTenant, foreignOrganization, foreignLocation);
            database.LocationMemberships.Add(new LocationMembershipModel
            {
                Id = Guid.NewGuid(),
                TenantId = foreignTenant.Id,
                OrganizationId = foreignOrganization.Id,
                LocationId = foreignLocation.Id,
                UserId = foreignUser.Id,
                Role = LocationMembershipRole.Employee,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
            });
            await database.SaveChangesAsync();
            foreignLocationId = foreignLocation.Id;
            foreignEmployeeId = foreignUser.Id;
        }

        using var createRequest = AuthorizedRequest(
            HttpMethod.Post,
            "/api/admin/organization/locations",
            adminToken);
        createRequest.Content = JsonContent.Create(new
        {
            name = $"Göteborg {suffix[..6]}",
            timeZoneId = "Europe/Stockholm",
            addressLine1 = "Kungsgatan 1",
            addressLine2 = (string?)null,
            postalCode = "411 19",
            city = "Göteborg",
            countryCode = "SE",
            contactEmail = (string?)null,
            contactPhone = (string?)null,
            visitInstructions = (string?)null,
        });
        using var createResponse = await _client!.SendAsync(createRequest);
        var created = await createResponse.Content.ReadFromJsonAsync<ManagedLocationDTO>();

        Assert.Multiple(() =>
        {
            Assert.That(createResponse.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            Assert.That(created, Is.Not.Null);
            Assert.That(created!.IsDefault, Is.False);
            Assert.That(created.IsActive, Is.True);
        });

        using var staffRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/admin/organization/staff",
            adminToken);
        using var staffResponse = await _client.SendAsync(staffRequest);
        var staff = await staffResponse.Content.ReadFromJsonAsync<List<OrganizationStaffMemberDTO>>();
        var employee = staff!.Single(member => member.Email == "employee@elsabeauty.se");

        using var assignRequest = AuthorizedRequest(
            HttpMethod.Put,
            $"/api/admin/organization/locations/{created!.Id}/staff/{employee.UserId}",
            adminToken);
        using var assignResponse = await _client.SendAsync(assignRequest);

        using var foreignLocationRequest = AuthorizedRequest(
            HttpMethod.Put,
            $"/api/admin/organization/locations/{foreignLocationId}/staff/{employee.UserId}",
            adminToken);
        using var foreignLocationResponse = await _client.SendAsync(foreignLocationRequest);

        using var foreignEmployeeRequest = AuthorizedRequest(
            HttpMethod.Put,
            $"/api/admin/organization/locations/{created.Id}/staff/{foreignEmployeeId}",
            adminToken);
        using var foreignEmployeeResponse = await _client.SendAsync(foreignEmployeeRequest);

        using var assertScope = _factory.Services.CreateScope();
        var assertDatabase = assertScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var membership = await assertDatabase.LocationMemberships.AsNoTracking().SingleAsync(candidate =>
            candidate.LocationId == created.Id && candidate.UserId == employee.UserId);
        var auditActions = await assertDatabase.AuditEvents.AsNoTracking()
            .Where(auditEvent =>
                auditEvent.TargetId == created.Id.ToString() ||
                (auditEvent.TargetId == employee.UserId &&
                 auditEvent.Metadata != null &&
                 auditEvent.Metadata.Contains(created.Id.ToString())))
            .Select(auditEvent => auditEvent.Action)
            .ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(staffResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(assignResponse.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(foreignLocationResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(foreignEmployeeResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(membership.TenantId, Is.EqualTo(_clinic.TenantId));
            Assert.That(membership.OrganizationId, Is.EqualTo(_clinic.OrganizationId));
            Assert.That(membership.Role, Is.EqualTo(LocationMembershipRole.Employee));
            Assert.That(auditActions, Does.Contain(AuditActions.LocationCreated));
            Assert.That(auditActions, Does.Contain(AuditActions.LocationMembershipGranted));
        });
    }

    [Test]
    public async Task Staff_invitation_is_single_use_scoped_and_drives_truthful_location_readiness()
    {
        var adminToken = await LoginAsync("admin@elsabeauty.se", "Password123!");
        var suffix = Guid.NewGuid().ToString("N");
        var email = $"invited-{suffix}@example.test";
        var foreignEmail = $"foreign-target-{suffix}@example.test";

        using var createRequest = AuthorizedRequest(
            HttpMethod.Post,
            "/api/admin/organization/locations",
            adminToken);
        createRequest.Content = JsonContent.Create(new
        {
            name = $"Invite branch {suffix[..6]}",
            timeZoneId = "Europe/Stockholm",
            addressLine1 = "Testgatan 1",
            addressLine2 = (string?)null,
            postalCode = "111 22",
            city = "Stockholm",
            countryCode = "SE",
            contactEmail = (string?)null,
            contactPhone = (string?)null,
            visitInstructions = (string?)null,
        });
        using var createResponse = await _client!.SendAsync(createRequest);
        var location = await createResponse.Content.ReadFromJsonAsync<ManagedLocationDTO>();
        Assert.That(createResponse.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        using var foreignInviteRequest = AuthorizedRequest(
            HttpMethod.Post,
            "/api/admin/organization/staff/invitations",
            adminToken);
        foreignInviteRequest.Content = JsonContent.Create(new
        {
            locationId = Guid.NewGuid(),
            firstName = "Foreign",
            lastName = "Target",
            email = foreignEmail,
        });
        using var foreignInviteResponse = await _client.SendAsync(foreignInviteRequest);

        using var inviteRequest = AuthorizedRequest(
            HttpMethod.Post,
            "/api/admin/organization/staff/invitations",
            adminToken);
        inviteRequest.Content = JsonContent.Create(new
        {
            locationId = location!.Id,
            firstName = "Invited",
            lastName = "Employee",
            email,
        });
        using var inviteResponse = await _client.SendAsync(inviteRequest);
        var invitation = await inviteResponse.Content.ReadFromJsonAsync<StaffInvitationResultDTO>();

        string userId;
        string token;
        using (var identityScope = _factory!.Services.CreateScope())
        {
            var userManager = identityScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(email)
                ?? throw new InvalidOperationException("Invited identity was not created.");
            userId = user.Id;
            token = await userManager.GenerateUserTokenAsync(
                user,
                TokenOptions.DefaultProvider,
                StaffIdentityService.InvitationPurpose);
            var isEmployee = await userManager.IsInRoleAsync(user, "Employee");
            Assert.Multiple(() =>
            {
                Assert.That(user.EmailConfirmed, Is.False);
                Assert.That(isEmployee, Is.True);
            });
        }

        using var readinessBeforeRequest = AuthorizedRequest(
            HttpMethod.Get,
            $"/api/admin/organization/locations/{location.Id}/readiness",
            adminToken);
        using var readinessBeforeResponse = await _client.SendAsync(readinessBeforeRequest);
        var readinessBefore = await readinessBeforeResponse.Content
            .ReadFromJsonAsync<LocationReadinessDTO>();

        using var staffBeforeRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/admin/organization/staff",
            adminToken);
        using var staffBeforeResponse = await _client.SendAsync(staffBeforeRequest);
        var staffBefore = await staffBeforeResponse.Content
            .ReadFromJsonAsync<List<OrganizationStaffMemberDTO>>();

        using var locationsBeforeRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/admin/organization/locations",
            adminToken);
        using var locationsBeforeResponse = await _client.SendAsync(locationsBeforeRequest);
        var locationsBefore = await locationsBeforeResponse.Content
            .ReadFromJsonAsync<List<ManagedLocationDTO>>();

        using var branchClient = _factory!.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost"),
        });
        using var selectBranchRequest = AuthorizedRequest(
            HttpMethod.Put,
            "/api/me/business-context/location",
            adminToken);
        selectBranchRequest.Content = JsonContent.Create(new { locationId = location.Id });
        using var selectBranchResponse = await branchClient.SendAsync(selectBranchRequest);
        using var employeesBeforeRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/users/employees",
            adminToken);
        using var employeesBeforeResponse = await branchClient.SendAsync(employeesBeforeRequest);
        var employeesBefore = await employeesBeforeResponse.Content
            .ReadFromJsonAsync<List<EmployeeDTO>>();

        using var acceptResponse = await _client.PostAsJsonAsync(
            "/api/auth/staff-invitations/accept",
            new
            {
                userId,
                token,
                password = "Integration123!",
                confirmPassword = "Integration123!",
            });
        using var repeatedAcceptResponse = await _client.PostAsJsonAsync(
            "/api/auth/staff-invitations/accept",
            new
            {
                userId,
                token,
                password = "Integration123!",
                confirmPassword = "Integration123!",
            });
        _ = await LoginAsync(email, "Integration123!");

        using var staffAfterRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/admin/organization/staff",
            adminToken);
        using var staffAfterResponse = await _client.SendAsync(staffAfterRequest);
        var staffAfter = await staffAfterResponse.Content
            .ReadFromJsonAsync<List<OrganizationStaffMemberDTO>>();

        using var locationsAfterRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/admin/organization/locations",
            adminToken);
        using var locationsAfterResponse = await _client.SendAsync(locationsAfterRequest);
        var locationsAfter = await locationsAfterResponse.Content
            .ReadFromJsonAsync<List<ManagedLocationDTO>>();
        using var employeesAfterRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/users/employees",
            adminToken);
        using var employeesAfterResponse = await branchClient.SendAsync(employeesAfterRequest);
        var employeesAfter = await employeesAfterResponse.Content
            .ReadFromJsonAsync<List<EmployeeDTO>>();

        using (var configureScope = _factory.Services.CreateScope())
        {
            var database = configureScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            var serviceId = await database.Services.AsNoTracking()
                .Where(service =>
                    service.TenantId == _clinic.TenantId &&
                    service.OrganizationId == _clinic.OrganizationId)
                .Select(service => service.Id)
                .FirstAsync();
            database.EmployeeServiceEligibilities.Add(new EmployeeServiceEligibilityModel
            {
                Id = Guid.NewGuid(),
                TenantId = _clinic.TenantId,
                OrganizationId = _clinic.OrganizationId,
                LocationId = location.Id,
                EmployeeId = userId,
                ServiceId = serviceId,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
            });
            database.EmployeeWorkDays.Add(new EmployeeWorkDayModel
            {
                Id = Guid.NewGuid(),
                TenantId = _clinic.TenantId,
                OrganizationId = _clinic.OrganizationId,
                LocationId = location.Id,
                EmployeeId = userId,
                Date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
                StartTime = TimeSpan.FromHours(9),
                EndTime = TimeSpan.FromHours(17),
            });
            await database.SaveChangesAsync();
        }

        using var readinessAfterRequest = AuthorizedRequest(
            HttpMethod.Get,
            $"/api/admin/organization/locations/{location.Id}/readiness",
            adminToken);
        using var readinessAfterResponse = await _client.SendAsync(readinessAfterRequest);
        var readinessAfter = await readinessAfterResponse.Content
            .ReadFromJsonAsync<LocationReadinessDTO>();

        using var assertScope = _factory.Services.CreateScope();
        var assertDatabase = assertScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var membership = await assertDatabase.LocationMemberships.AsNoTracking().SingleAsync(candidate =>
            candidate.LocationId == location.Id && candidate.UserId == userId);
        var foreignIdentityExists = await assertDatabase.Users.AsNoTracking()
            .AnyAsync(user => user.Email == foreignEmail);
        var provisionAudit = await assertDatabase.AuditEvents.AsNoTracking().SingleAsync(audit =>
            audit.Action == AuditActions.StaffAccessProvisioned && audit.TargetId == userId);

        Assert.Multiple(() =>
        {
            Assert.That(foreignInviteResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(foreignIdentityExists, Is.False,
                "a rejected location target must not create an Identity row");
            Assert.That(inviteResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(invitation!.EmailSent, Is.True);
            Assert.That(readinessBeforeResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(readinessBefore!.IsBookingReady, Is.False);
            Assert.That(readinessBefore.AssignedEmployeeCount, Is.Zero);
            Assert.That(readinessBefore.MissingRequirements, Does.Contain("assigned_employee"));
            Assert.That(readinessBefore.MissingRequirements, Does.Contain("service_eligibility"));
            Assert.That(readinessBefore.MissingRequirements, Does.Contain("future_work_day"));
            Assert.That(staffBefore!.Any(member => member.Email == email), Is.False);
            Assert.That(locationsBefore!.Single(item => item.Id == location.Id).EmployeeCount, Is.Zero);
            Assert.That(selectBranchResponse.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(employeesBefore!.Any(employee => employee.Id == userId), Is.False);
            Assert.That(acceptResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(repeatedAcceptResponse.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(staffAfter!.Any(member =>
                member.Email == email &&
                member.Locations.Any(item => item.LocationId == location.Id)), Is.True);
            Assert.That(locationsAfter!.Single(item => item.Id == location.Id).EmployeeCount, Is.EqualTo(1));
            Assert.That(employeesAfter!.Any(employee => employee.Id == userId), Is.True);
            Assert.That(membership.TenantId, Is.EqualTo(_clinic.TenantId));
            Assert.That(membership.OrganizationId, Is.EqualTo(_clinic.OrganizationId));
            Assert.That(membership.Role, Is.EqualTo(LocationMembershipRole.Employee));
            Assert.That(provisionAudit.TenantId, Is.EqualTo(_clinic.TenantId));
            Assert.That(provisionAudit.OrganizationId, Is.EqualTo(_clinic.OrganizationId));
            Assert.That(readinessAfterResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(readinessAfter!.IsBookingReady, Is.True);
            Assert.That(readinessAfter.BookableEmployeeCount, Is.EqualTo(1));
            Assert.That(readinessAfter.MissingRequirements, Is.Empty);
        });
    }

    [Test]
    public async Task Active_location_selection_is_membership_validated_and_user_bound()
    {
        using var selectionClient = _factory!.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost"),
        });
        var suffix = Guid.NewGuid().ToString("N");
        var branch = new LocationModel
        {
            Id = Guid.NewGuid(),
            TenantId = _clinic.TenantId,
            OrganizationId = _clinic.OrganizationId,
            Name = $"Selection branch {suffix[..6]}",
            Slug = $"selection-branch-{suffix}",
            TimeZoneId = "Europe/Stockholm",
            IsDefault = false,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        };
        var foreignTenant = new TenantModel
        {
            Id = Guid.NewGuid(),
            Name = $"Selection foreign tenant {suffix[..6]}",
            Slug = $"selection-foreign-tenant-{suffix}",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        };
        var foreignOrganization = new OrganizationModel
        {
            Id = Guid.NewGuid(),
            TenantId = foreignTenant.Id,
            Name = $"Selection foreign organization {suffix[..6]}",
            Slug = $"selection-foreign-org-{suffix}",
            IsDefault = true,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        };
        var foreignLocation = new LocationModel
        {
            Id = Guid.NewGuid(),
            TenantId = foreignTenant.Id,
            OrganizationId = foreignOrganization.Id,
            Name = $"Selection foreign location {suffix[..6]}",
            Slug = $"selection-foreign-location-{suffix}",
            TimeZoneId = "Europe/Stockholm",
            IsDefault = true,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        };
        var unassignedEmail = $"selection-unassigned-{suffix}@example.test";

        using (var arrangeScope = _factory!.Services.CreateScope())
        {
            var database = arrangeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            var userManager = arrangeScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var unassignedEmployee = new ApplicationUser
            {
                UserName = unassignedEmail,
                Email = unassignedEmail,
                EmailConfirmed = true,
                FirstName = "Unassigned",
                LastName = "Employee",
            };
            var createUser = await userManager.CreateAsync(
                unassignedEmployee,
                "Integration123!");
            Assert.That(createUser.Succeeded, Is.True);
            var addRole = await userManager.AddToRoleAsync(unassignedEmployee, "Employee");
            Assert.That(addRole.Succeeded, Is.True);

            database.AddRange(branch, foreignTenant, foreignOrganization, foreignLocation);
            database.LocationMemberships.AddRange(
                new LocationMembershipModel
                {
                    Id = Guid.NewGuid(),
                    TenantId = _clinic.TenantId,
                    OrganizationId = _clinic.OrganizationId,
                    LocationId = branch.Id,
                    UserId = _employeeId,
                    Role = LocationMembershipRole.Employee,
                    IsActive = true,
                    CreatedAt = DateTime.UtcNow,
                },
                new LocationMembershipModel
                {
                    Id = Guid.NewGuid(),
                    TenantId = _clinic.TenantId,
                    OrganizationId = _clinic.OrganizationId,
                    LocationId = _clinic.LocationId,
                    UserId = unassignedEmployee.Id,
                    Role = LocationMembershipRole.Employee,
                    IsActive = true,
                    CreatedAt = DateTime.UtcNow,
                });
            await database.SaveChangesAsync();
        }

        var adminToken = await LoginAsync("admin@elsabeauty.se", "Password123!");
        using var adminLocationsResponse = await SendAuthorizedAsync(selectionClient,
            HttpMethod.Get,
            "/api/me/business-context/locations",
            adminToken);
        var adminLocations = await adminLocationsResponse.Content
            .ReadFromJsonAsync<List<BusinessLocationOptionDTO>>();
        using var adminSelectionResponse = await SendLocationSelectionAsync(selectionClient,
            adminToken,
            branch.Id);
        using var adminContextResponse = await SendAuthorizedAsync(selectionClient,
            HttpMethod.Get,
            "/api/me/business-context",
            adminToken);
        var adminContext = await adminContextResponse.Content
            .ReadFromJsonAsync<BusinessContextDTO>();

        using var employeeLocationsResponse = await SendAuthorizedAsync(selectionClient,
            HttpMethod.Get,
            "/api/me/business-context/locations",
            _employeeToken);
        var employeeLocations = await employeeLocationsResponse.Content
            .ReadFromJsonAsync<List<BusinessLocationOptionDTO>>();
        using var employeeSelectionResponse = await SendLocationSelectionAsync(selectionClient,
            _employeeToken,
            branch.Id);
        using var employeeContextResponse = await SendAuthorizedAsync(selectionClient,
            HttpMethod.Get,
            "/api/me/business-context",
            _employeeToken);
        var employeeContext = await employeeContextResponse.Content
            .ReadFromJsonAsync<BusinessContextDTO>();

        var unassignedToken = await LoginAsync(unassignedEmail, "Integration123!");
        using var unassignedLocationsResponse = await SendAuthorizedAsync(selectionClient,
            HttpMethod.Get,
            "/api/me/business-context/locations",
            unassignedToken);
        var unassignedLocations = await unassignedLocationsResponse.Content
            .ReadFromJsonAsync<List<BusinessLocationOptionDTO>>();
        using var unassignedSelectionResponse = await SendLocationSelectionAsync(selectionClient,
            unassignedToken,
            branch.Id);

        using var customerLocationsResponse = await SendAuthorizedAsync(selectionClient,
            HttpMethod.Get,
            "/api/me/business-context/locations",
            _customerToken);
        var customerLocations = await customerLocationsResponse.Content
            .ReadFromJsonAsync<List<BusinessLocationOptionDTO>>();
        using var customerSelectionResponse = await SendLocationSelectionAsync(selectionClient,
            _customerToken,
            branch.Id);
        using var foreignSelectionResponse = await SendLocationSelectionAsync(selectionClient,
            adminToken,
            foreignLocation.Id);

        using var tamperedClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false,
        });
        using var tamperedRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/me/business-context",
            adminToken);
        tamperedRequest.Headers.TryAddWithoutValidation(
            "Cookie",
            $"{API_Layer.Tenancy.BusinessScopeSelectionCookie.CookieName}=tampered");
        using var tamperedResponse = await tamperedClient.SendAsync(tamperedRequest);
        var tamperedContext = await tamperedResponse.Content
            .ReadFromJsonAsync<BusinessContextDTO>();

        Assert.Multiple(() =>
        {
            Assert.That(adminLocationsResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(adminLocations!.Select(location => location.Id), Does.Contain(branch.Id));
            Assert.That(adminSelectionResponse.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(adminContext!.Location.Id, Is.EqualTo(branch.Id));
            Assert.That(employeeLocations!.Select(location => location.Id), Does.Contain(branch.Id));
            Assert.That(employeeSelectionResponse.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(employeeContext!.Location.Id, Is.EqualTo(branch.Id));
            Assert.That(unassignedLocations!.Select(location => location.Id),
                Is.EquivalentTo(new[] { _clinic.LocationId }));
            Assert.That(unassignedSelectionResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(customerLocations, Is.Empty);
            Assert.That(customerSelectionResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(foreignSelectionResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(tamperedResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(tamperedContext!.Location.Id, Is.EqualTo(_clinic.LocationId));
        });
    }

    private static Task<HttpResponseMessage> SendAuthorizedAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string accessToken)
    {
        return client.SendAsync(AuthorizedRequest(method, path, accessToken));
    }

    private static Task<HttpResponseMessage> SendLocationSelectionAsync(
        HttpClient client,
        string accessToken,
        Guid locationId)
    {
        var request = AuthorizedRequest(
            HttpMethod.Put,
            "/api/me/business-context/location",
            accessToken);
        request.Content = JsonContent.Create(new { locationId });
        return client.SendAsync(request);
    }

    [Test]
    public async Task Account_anonymization_audit_failure_rolls_back_identity_and_refresh_tokens()
    {
        var email = $"rollback-{Guid.NewGuid():N}@example.test";
        string userId;
        Guid refreshTokenId;

        using (var arrangeScope = _factory!.Services.CreateScope())
        {
            var userManager = arrangeScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                FirstName = "Atomic",
                LastName = "User",
            };
            var created = await userManager.CreateAsync(user, "Integration123!");
            Assert.That(created.Succeeded, Is.True,
                string.Join(", ", created.Errors.Select(error => error.Description)));
            userId = user.Id;

            var refreshTokens = arrangeScope.ServiceProvider.GetRequiredService<IRefreshTokenService>();
            var generated = await refreshTokens.GenerateRefreshTokenAsync(userId);
            refreshTokenId = generated.TokenEntity.Id;

            var audit = A.Fake<IAuditEventWriter>();
            A.CallTo(() => audit.AppendRequiredAsync(
                    A<AuditEventDraft>._, A<CancellationToken>._))
                .Throws(new InvalidOperationException("forced audit failure"));
            var handler = new DeleteMyAccountCommandHandler(
                arrangeScope.ServiceProvider.GetRequiredService<IUserRepository>(),
                A.Fake<IFileService>(),
                refreshTokens,
                NullLogger<DeleteMyAccountCommandHandler>.Instance,
                audit,
                arrangeScope.ServiceProvider.GetRequiredService<IApplicationTransactionManager>());

            Assert.ThrowsAsync<InvalidOperationException>(
                () => handler.Handle(new DeleteMyAccountCommand(userId), CancellationToken.None));
        }

        using var assertScope = _factory!.Services.CreateScope();
        var database = assertScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var persistedUser = await database.Users.AsNoTracking().SingleAsync(user => user.Id == userId);
        var persistedToken = await database.UserRefreshTokens.AsNoTracking()
            .SingleAsync(token => token.Id == refreshTokenId);

        Assert.Multiple(() =>
        {
            Assert.That(persistedUser.IsDeleted, Is.False);
            Assert.That(persistedUser.Email, Is.EqualTo(email));
            Assert.That(persistedUser.FirstName, Is.EqualTo("Atomic"));
            Assert.That(persistedUser.PasswordHash, Is.Not.Null);
            Assert.That(persistedToken.RevokedAt, Is.Null,
                "refresh-token revocation must roll back with anonymization and audit");
            Assert.That(database.AuditEvents.AsNoTracking()
                .Any(auditEvent => auditEvent.TargetId == userId), Is.False);
        });
    }

    [Test]
    public async Task Immediate_audit_append_never_saves_unrelated_tracked_changes()
    {
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditEventWriter>();
        var pendingUserId = Guid.NewGuid().ToString();
        database.Users.Add(new ApplicationUser
        {
            Id = pendingUserId,
            UserName = $"pending-{pendingUserId}",
        });
        var draft = new AuditEventDraft(
            AuditActions.AccountAnonymized,
            AuditTargetTypes.ApplicationUser,
            pendingUserId,
            AuditOutcome.Success,
            PlatformScoped: true);

        Assert.ThrowsAsync<InvalidOperationException>(
            () => audit.AppendRequiredAsync(draft, CancellationToken.None));
        await audit.AppendBestEffortAsync(draft, CancellationToken.None);

        await using var verification = new ElsaBeautyDbContext(
            new DbContextOptionsBuilder<ElsaBeautyDbContext>()
                .UseSqlServer(database.Database.GetConnectionString())
                .Options);
        Assert.Multiple(() =>
        {
            Assert.That(verification.Users.AsNoTracking().Any(user => user.Id == pendingUserId), Is.False);
            Assert.That(verification.AuditEvents.AsNoTracking()
                .Any(auditEvent => auditEvent.TargetId == pendingUserId), Is.False);
        });
    }

    [Test]
    public async Task Elsa_hierarchy_and_legacy_staff_memberships_are_backfilled()
    {
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        var admin = await userManager.FindByEmailAsync("admin@elsabeauty.se")
            ?? throw new InvalidOperationException("The expected seeded admin was not created.");
        var employee = await userManager.FindByEmailAsync("employee@elsabeauty.se")
            ?? throw new InvalidOperationException("The expected seeded employee was not created.");
        var customer = await userManager.FindByEmailAsync("customer@elsabeauty.se")
            ?? throw new InvalidOperationException("The expected seeded customer was not created.");

        var tenant = await database.Tenants.AsNoTracking()
            .SingleAsync(model => model.Id == _clinic.TenantId);
        var organization = await database.Organizations.AsNoTracking()
            .SingleAsync(model => model.Id == _clinic.OrganizationId);
        var location = await database.Locations.AsNoTracking()
            .SingleAsync(model => model.Id == _clinic.LocationId);
        var adminTenantMembership = await database.TenantMemberships
            .AsNoTracking()
            .SingleAsync(membership =>
                membership.TenantId == _clinic.TenantId &&
                membership.UserId == admin.Id);
        var adminOrganizationMembership = await database.OrganizationMemberships
            .AsNoTracking()
            .SingleAsync(membership =>
                membership.OrganizationId == _clinic.OrganizationId &&
                membership.UserId == admin.Id);
        var adminLocationMembership = await database.LocationMemberships
            .AsNoTracking()
            .SingleAsync(membership =>
                membership.LocationId == _clinic.LocationId &&
                membership.UserId == admin.Id);
        var employeeLocationMembership = await database.LocationMemberships
            .AsNoTracking()
            .SingleAsync(membership =>
                membership.LocationId == _clinic.LocationId &&
                membership.UserId == employee.Id);
        var customerMembershipCount = await database.TenantMemberships
            .CountAsync(membership => membership.UserId == customer.Id)
            + await database.OrganizationMemberships
                .CountAsync(membership => membership.UserId == customer.Id)
            + await database.LocationMemberships
                .CountAsync(membership => membership.UserId == customer.Id);

        Assert.Multiple(() =>
        {
            Assert.That(tenant.Id, Is.EqualTo(_clinic.TenantId));
            Assert.That(tenant.IsActive, Is.True);
            Assert.That(organization.Id, Is.EqualTo(_clinic.OrganizationId));
            Assert.That(organization.TenantId, Is.EqualTo(tenant.Id));
            Assert.That(organization.IsDefault, Is.True);
            Assert.That(location.Id, Is.EqualTo(_clinic.LocationId));
            Assert.That(location.Name, Is.EqualTo("Huvudsalong"));
            Assert.That(location.TenantId, Is.EqualTo(tenant.Id));
            Assert.That(location.OrganizationId, Is.EqualTo(organization.Id));
            Assert.That(location.IsDefault, Is.True);
            Assert.That(adminTenantMembership.Role, Is.EqualTo(TenantMembershipRole.Owner));
            Assert.That(adminOrganizationMembership.Role, Is.EqualTo(OrganizationMembershipRole.Administrator));
            Assert.That(adminLocationMembership.Role, Is.EqualTo(LocationMembershipRole.Employee));
            Assert.That(employeeLocationMembership.Role, Is.EqualTo(LocationMembershipRole.Employee));
            Assert.That(customerMembershipCount, Is.Zero);
        });
    }

    [Test]
    public async Task Default_scope_is_resolved_server_side_with_membership_roles()
    {
        using var scope = _factory!.Services.CreateScope();
        var resolver = scope.ServiceProvider.GetRequiredService<IBusinessScopeResolver>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        var admin = await userManager.FindByEmailAsync("admin@elsabeauty.se")
            ?? throw new InvalidOperationException("The expected seeded admin was not created.");
        var employee = await userManager.FindByEmailAsync("employee@elsabeauty.se")
            ?? throw new InvalidOperationException("The expected seeded employee was not created.");
        var customer = await userManager.FindByEmailAsync("customer@elsabeauty.se")
            ?? throw new InvalidOperationException("The expected seeded customer was not created.");

        var adminScope = await resolver.ResolveDefaultAsync(admin.Id);
        var employeeScope = await resolver.ResolveDefaultAsync(employee.Id);
        var customerScope = await resolver.ResolveDefaultAsync(customer.Id);
        var anonymousScope = await resolver.ResolveDefaultAsync(userId: null);

        Assert.Multiple(() =>
        {
            Assert.That(adminScope, Is.Not.Null);
            Assert.That(adminScope!.TenantId, Is.EqualTo(_clinic.TenantId));
            Assert.That(adminScope.OrganizationId, Is.EqualTo(_clinic.OrganizationId));
            Assert.That(adminScope.LocationId, Is.EqualTo(_clinic.LocationId));
            Assert.That(adminScope.TenantRole, Is.EqualTo(TenantMembershipRole.Owner));
            Assert.That(adminScope.OrganizationRole, Is.EqualTo(OrganizationMembershipRole.Administrator));
            Assert.That(adminScope.LocationRole, Is.EqualTo(LocationMembershipRole.Employee));
            Assert.That(adminScope.HasStaffMembership, Is.True);

            Assert.That(employeeScope!.TenantRole, Is.Null);
            Assert.That(employeeScope.OrganizationRole, Is.Null);
            Assert.That(employeeScope.LocationRole, Is.EqualTo(LocationMembershipRole.Employee));
            Assert.That(employeeScope.HasStaffMembership, Is.True);

            Assert.That(customerScope!.HasStaffMembership, Is.False);
            Assert.That(anonymousScope!.UserId, Is.Null);
            Assert.That(anonymousScope.HasStaffMembership, Is.False);
        });
    }

    [Test]
    public async Task Business_scope_directory_returns_only_active_hierarchy_locations()
    {
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var suffix = Guid.NewGuid().ToString("N");
        var tenant = new TenantModel
        {
            Id = Guid.NewGuid(),
            Name = "Directory tenant",
            Slug = $"directory-tenant-{suffix}",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        var activeOrganization = new OrganizationModel
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Active organization",
            Slug = $"active-org-{suffix}",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        var inactiveOrganization = new OrganizationModel
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            Name = "Inactive organization",
            Slug = $"inactive-org-{suffix}",
            IsActive = false,
            CreatedAt = DateTime.UtcNow
        };
        var activeLocation = new LocationModel
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            OrganizationId = activeOrganization.Id,
            Name = "Active location",
            Slug = $"active-location-{suffix}",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        var inactiveLocation = new LocationModel
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            OrganizationId = activeOrganization.Id,
            Name = "Inactive location",
            Slug = $"inactive-location-{suffix}",
            IsActive = false,
            CreatedAt = DateTime.UtcNow
        };
        var inactiveOrganizationLocation = new LocationModel
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            OrganizationId = inactiveOrganization.Id,
            Name = "Inactive organization location",
            Slug = $"inactive-org-location-{suffix}",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        database.AddRange(
            tenant,
            activeOrganization,
            inactiveOrganization,
            activeLocation,
            inactiveLocation,
            inactiveOrganizationLocation);
        await database.SaveChangesAsync();

        var directory = scope.ServiceProvider.GetRequiredService<IBusinessScopeDirectory>();
        var coordinates = await directory.GetActiveLocationScopesAsync();

        Assert.Multiple(() =>
        {
            Assert.That(coordinates, Does.Contain(new BusinessScopeCoordinates(
                tenant.Id, activeOrganization.Id, activeLocation.Id)));
            Assert.That(coordinates.Any(item => item.LocationId == inactiveLocation.Id), Is.False);
            Assert.That(coordinates.Any(item => item.LocationId == inactiveOrganizationLocation.Id), Is.False);
        });
    }

    /// <summary>
    /// ADR 0023 steg 3. Testet hette tidigare
    /// <c>Scoped_aggregate_roots_receive_the_legacy_scope_database_defaults</c> och
    /// låste fast motsatsen: att databasen fyllde i kliniken åt en skrivning som
    /// utelämnat den. Det var rätt så länge det fanns rader från tiden före
    /// klinikbegreppet. Nu är samma beteende en tyst felkälla — en glömd klinik
    /// blev den här klinikens rad — och kravet är omvänt.
    /// </summary>
    [Test]
    public async Task A_write_without_a_clinic_is_rejected_instead_of_being_given_one()
    {
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();

        var unscopedCategory = new CategoryModel
        {
            Id = Guid.NewGuid(),
            Name = $"Integration scope {Guid.NewGuid():N}"
        };

        database.Categories.Add(unscopedCategory);

        Assert.That(
            async () => await database.SaveChangesAsync(),
            Throws.InstanceOf<DbUpdateException>(),
            "En rad utan klinik måste avvisas av databasen, inte tilldelas en.");

        database.ChangeTracker.Clear();

        var stored = await database.Categories
            .AsNoTracking()
            .AnyAsync(model => model.Id == unscopedCategory.Id);

        Assert.That(stored, Is.False, "Den avvisade raden får inte finnas kvar.");
    }

    /// <summary>
    /// Motsatsen till testet ovan: allt appen själv skriver bär driftsättningens
    /// klinik. Identiteterna läses ur databasen, inte ur en konstant, eftersom
    /// kliniken numera kommer från konfiguration.
    /// </summary>
    [Test]
    public async Task Everything_the_application_writes_carries_the_deployments_clinic()
    {
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();

        // Andra tester i sviten skapar egna tenanter med egna standardplatser, så
        // IsDefault ensamt pekar inte ut rätt klinik. Slug:arna gör det exakt,
        // precis som resolvern i produktionskoden.
        var deployment = scope.ServiceProvider.GetRequiredService<DeploymentScopeOptions>();
        var clinic = await database.Locations
            .AsNoTracking()
            .Where(location =>
                location.Tenant.Slug == deployment.TenantSlug &&
                location.Organization.Slug == deployment.OrganizationSlug &&
                location.IsDefault)
            .Select(location => new
            {
                location.TenantId,
                location.OrganizationId,
                LocationId = location.Id
            })
            .SingleAsync();

        var serviceScope = await database.Services
            .Where(model => model.Id == _serviceId)
            .Select(model => new { model.TenantId, model.OrganizationId })
            .SingleAsync();
        var conversationScope = await database.Conversations
            .Where(model => model.Id == _conversationId)
            .Select(model => new { model.TenantId, model.OrganizationId })
            .SingleAsync();
        var bookingScope = await database.Bookings
            .Where(model => model.Id == _bookingId)
            .Select(model => new { model.TenantId, model.OrganizationId, model.LocationId })
            .SingleAsync();
        var scheduleScope = await database.EmployeeSchedules
            .Where(model => model.EmployeeId == _employeeId)
            .Select(model => new { model.TenantId, model.OrganizationId, model.LocationId })
            .FirstAsync();

        Assert.Multiple(() =>
        {
            Assert.That(serviceScope.TenantId, Is.EqualTo(clinic.TenantId));
            Assert.That(serviceScope.OrganizationId, Is.EqualTo(clinic.OrganizationId));
            Assert.That(conversationScope.TenantId, Is.EqualTo(clinic.TenantId));
            Assert.That(conversationScope.OrganizationId, Is.EqualTo(clinic.OrganizationId));
            Assert.That(bookingScope.TenantId, Is.EqualTo(clinic.TenantId));
            Assert.That(bookingScope.OrganizationId, Is.EqualTo(clinic.OrganizationId));
            Assert.That(bookingScope.LocationId, Is.EqualTo(clinic.LocationId));
            Assert.That(scheduleScope.TenantId, Is.EqualTo(clinic.TenantId));
            Assert.That(scheduleScope.OrganizationId, Is.EqualTo(clinic.OrganizationId));
            Assert.That(scheduleScope.LocationId, Is.EqualTo(clinic.LocationId));
        });
    }

}
