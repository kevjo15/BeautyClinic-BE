using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Application_Layer.Commands.CategoryCommands.CreateCategory;
using Application_Layer.Commands.ServiceCommands.CreateService;
using Application_Layer.Commands.ServiceCommands.UploadServiceImage;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Jwt;
using Application_Layer.Queries.ServiceQueries.GetAllServices;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using FakeItEasy;
using Infrastructure_Layer.Database;
using Infrastructure_Layer.Identity;
using Infrastructure_Layer.Tenancy;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Test_Layer.Integration;

public sealed partial class ConversationTransportIntegrationTests
{
    [Test]
    public async Task Default_http_catalog_cannot_enumerate_or_mutate_a_second_tenant()
    {
        var secondary = await SeedSecondaryCatalogAsync();

        using var servicesResponse = await _client!.GetAsync("/api/services");
        using var categoriesResponse = await _client.GetAsync("/api/categories/with-services");
        using var byForeignCategoryResponse = await _client.GetAsync(
            $"/api/services/category/{secondary.CategoryId}");
        var visibleServices = await servicesResponse.Content.ReadFromJsonAsync<List<ServiceDTO>>() ?? [];
        var visibleCategories = await categoriesResponse.Content
            .ReadFromJsonAsync<List<CategoryWithServicesDTO>>() ?? [];
        var servicesForForeignCategory = await byForeignCategoryResponse.Content
            .ReadFromJsonAsync<List<ServiceDTO>>() ?? [];

        var adminToken = await GenerateAccessTokenAsync("admin@elsabeauty.se");
        using var updateRequest = AuthorizedRequest(
            HttpMethod.Put,
            $"/api/services/{secondary.ServiceId}",
            adminToken);
        updateRequest.Content = JsonContent.Create(new ServiceDTO
        {
            Name = "Cross-tenant overwrite",
            Description = "Must not be persisted",
            Duration = TimeSpan.FromMinutes(45),
            Price = 999m
        });
        using var updateResponse = await _client.SendAsync(updateRequest);

        using var deleteRequest = AuthorizedRequest(
            HttpMethod.Delete,
            $"/api/services/{secondary.ServiceId}",
            adminToken);
        using var deleteResponse = await _client.SendAsync(deleteRequest);

        using var verificationScope = _factory!.Services.CreateScope();
        var database = verificationScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var persistedService = await database.Services
            .AsNoTracking()
            .SingleAsync(service => service.Id == secondary.ServiceId);

        Assert.Multiple(() =>
        {
            Assert.That(servicesResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(categoriesResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(byForeignCategoryResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(visibleServices.Any(service => service.Id == secondary.ServiceId), Is.False);
            Assert.That(visibleCategories.Any(category => category.Id == secondary.CategoryId), Is.False);
            Assert.That(servicesForForeignCategory, Is.Empty);
            Assert.That(updateResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(deleteResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(persistedService.Name, Is.EqualTo(secondary.ServiceName));
        });
    }

    [Test]
    public async Task Service_image_upload_cannot_address_a_known_second_tenant_service_id()
    {
        var secondary = await SeedSecondaryCatalogAsync();
        var adminToken = await GenerateAccessTokenAsync("admin@elsabeauty.se");
        using var request = AuthorizedRequest(
            HttpMethod.Post,
            $"/api/services/{secondary.ServiceId}/image",
            adminToken);
        using var form = new MultipartFormDataContent();
        // Giltig PNG-signatur så begäran passerar bildsignaturvalideringen och
        // når den scopade uppslagningen som ska neka den.
        using var image = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]);
        image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(image, "file", "service.png");
        request.Content = form;

        using var response = await _client!.SendAsync(request);

        using var verificationScope = _factory!.Services.CreateScope();
        var database = verificationScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var persistedImagePath = await database.Services
            .Where(service => service.Id == secondary.ServiceId)
            .Select(service => service.ImageUrl)
            .SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(persistedImagePath, Is.Empty);
        });
    }

    [Test]
    public async Task Catalog_writes_take_scope_from_the_server_context()
    {
        var categoryName = $"Scoped category {Guid.NewGuid():N}";
        var serviceName = $"Scoped service {Guid.NewGuid():N}";
        var adminToken = await GenerateAccessTokenAsync("admin@elsabeauty.se");

        using var categoryRequest = AuthorizedRequest(HttpMethod.Post, "/api/categories", adminToken);
        categoryRequest.Content = JsonContent.Create(new CategoryCreateDTO
        {
            CategoryName = categoryName
        });
        using var categoryResponse = await _client!.SendAsync(categoryRequest);
        var createdCategory = await categoryResponse.Content.ReadFromJsonAsync<CategoryModel>();

        using var serviceRequest = AuthorizedRequest(HttpMethod.Post, "/api/services", adminToken);
        serviceRequest.Content = JsonContent.Create(new ServiceDTO
        {
            Name = serviceName,
            Description = "Created through a server-resolved Elsa request scope.",
            Duration = TimeSpan.FromMinutes(30),
            Price = 650m
        });
        using var serviceResponse = await _client.SendAsync(serviceRequest);
        var createdService = await serviceResponse.Content.ReadFromJsonAsync<ServiceModel>();

        Assert.That(createdCategory, Is.Not.Null);
        Assert.That(createdService, Is.Not.Null);

        using var verificationScope = _factory!.Services.CreateScope();
        var database = verificationScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var categoryScope = await database.Categories
            .Where(category => category.Id == createdCategory!.Id)
            .Select(category => new { category.TenantId, category.OrganizationId })
            .SingleAsync();
        var serviceScope = await database.Services
            .Where(service => service.Id == createdService!.Id)
            .Select(service => new { service.TenantId, service.OrganizationId })
            .SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(categoryResponse.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            Assert.That(serviceResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(categoryScope.TenantId, Is.EqualTo(_clinic.TenantId));
            Assert.That(categoryScope.OrganizationId, Is.EqualTo(_clinic.OrganizationId));
            Assert.That(serviceScope.TenantId, Is.EqualTo(_clinic.TenantId));
            Assert.That(serviceScope.OrganizationId, Is.EqualTo(_clinic.OrganizationId));
        });
    }

    [Test]
    public async Task Global_admin_without_scoped_membership_cannot_mutate_the_catalog()
    {
        var email = $"unscoped-admin-{Guid.NewGuid():N}@elsabeauty.test";
        var categoryName = $"Forbidden category {Guid.NewGuid():N}";

        using (var identityScope = _factory!.Services.CreateScope())
        {
            var userManager = identityScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                FirstName = "Unscoped",
                LastName = "Admin",
                EmailConfirmed = true
            };
            var createResult = await userManager.CreateAsync(user, "IntegrationOnly123!");
            var roleResult = await userManager.AddToRoleAsync(user, "Admin");
            Assert.Multiple(() =>
            {
                Assert.That(createResult.Succeeded, Is.True);
                Assert.That(roleResult.Succeeded, Is.True);
            });
        }

        var token = await GenerateAccessTokenAsync(email);
        using var request = AuthorizedRequest(HttpMethod.Post, "/api/categories", token);
        request.Content = JsonContent.Create(new CategoryCreateDTO
        {
            CategoryName = categoryName
        });
        using var response = await _client!.SendAsync(request);

        using var verificationScope = _factory!.Services.CreateScope();
        var database = verificationScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var rowExists = await database.Categories.AnyAsync(category => category.Name == categoryName);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(rowExists, Is.False);
        });
    }

    [Test]
    public async Task Explicit_internal_second_tenant_scope_has_positive_catalog_access()
    {
        var secondary = await SeedSecondaryCatalogAsync(includeAdminMembership: true);

        using var scope = _factory!.Services.CreateScope();
        var initializer = scope.ServiceProvider.GetRequiredService<IBusinessScopeInitializer>();
        initializer.Initialize(new ResolvedBusinessScope(
            secondary.TenantId,
            secondary.OrganizationId,
            secondary.LocationId,
            secondary.AdminUserId,
            TenantRole: null,
            OrganizationMembershipRole.Administrator,
            LocationRole: null));

        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var visibleServices = (await mediator.Send(new GetAllServicesQuery())).ToList();
        var createResult = await mediator.Send(new CreateCategoryCommand(
            $"Secondary created {Guid.NewGuid():N}"));

        Assert.Multiple(() =>
        {
            Assert.That(visibleServices.Any(service => service.Id == secondary.ServiceId), Is.True);
            Assert.That(visibleServices.Any(service => service.Name == "Läppfillers 1 ml"), Is.False);
            Assert.That(createResult.Successful, Is.True);
            Assert.That(createResult.Data!.TenantId, Is.EqualTo(secondary.TenantId));
            Assert.That(createResult.Data.OrganizationId, Is.EqualTo(secondary.OrganizationId));
        });
    }

    [Test]
    public async Task Explicit_internal_second_tenant_scope_persists_its_own_service_image_namespace()
    {
        var secondary = await SeedSecondaryCatalogAsync(includeAdminMembership: true);
        var fileId = Guid.NewGuid();
        var expectedPath =
            $"images/{OwnedFilePathPolicy.CreateServiceBlobName(new ServiceImageOwner(
                secondary.TenantId,
                secondary.OrganizationId,
                secondary.ServiceId), fileId, ".png")}";

        using (var scope = _factory!.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IBusinessScopeInitializer>().Initialize(
                new ResolvedBusinessScope(
                    secondary.TenantId,
                    secondary.OrganizationId,
                    secondary.LocationId,
                    secondary.AdminUserId,
                    TenantRole: null,
                    OrganizationMembershipRole.Administrator,
                    LocationRole: null));
            var files = A.Fake<IFileService>();
            A.CallTo(() => files.UploadServiceImageAsync(
                    A<ServiceImageOwner>.That.Matches(owner =>
                        owner.TenantId == secondary.TenantId &&
                        owner.OrganizationId == secondary.OrganizationId &&
                        owner.ServiceId == secondary.ServiceId),
                    A<FileUploadRequest>._,
                    A<CancellationToken>._))
                .Returns((expectedPath, "https://signed.example/secondary"));
            var handler = new UploadServiceImageHandler(
                scope.ServiceProvider.GetRequiredService<IServiceRepository>(),
                files,
                scope.ServiceProvider.GetRequiredService<ICatalogAuthorizationService>(),
                scope.ServiceProvider.GetRequiredService<IBusinessScopeAccessor>(),
                NullLogger<UploadServiceImageHandler>.Instance);

            var result = await handler.Handle(
                new UploadServiceImageCommand(
                    secondary.ServiceId,
                    new FileUploadRequest("service.png", "image/png", [1, 2, 3])),
                CancellationToken.None);

            Assert.That(result.Successful, Is.True);
        }

        using var verificationScope = _factory!.Services.CreateScope();
        var database = verificationScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var persistedPath = await database.Services
            .Where(service => service.Id == secondary.ServiceId)
            .Select(service => service.ImageUrl)
            .SingleAsync();
        Assert.That(persistedPath, Is.EqualTo(expectedPath));
    }

    private async Task<SecondaryCatalogScenario> SeedSecondaryCatalogAsync(
        bool includeAdminMembership = false)
    {
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var admin = await userManager.FindByEmailAsync("admin@elsabeauty.se")
            ?? throw new InvalidOperationException("The expected seeded admin was not created.");

        var suffix = Guid.NewGuid().ToString("N");
        var tenantId = Guid.NewGuid();
        var organizationId = Guid.NewGuid();
        var locationId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var serviceName = $"Secondary service {suffix}";
        var createdAt = DateTime.UtcNow;

        database.Tenants.Add(new TenantModel
        {
            Id = tenantId,
            Name = $"Secondary tenant {suffix}",
            Slug = $"secondary-{suffix}",
            IsActive = true,
            CreatedAt = createdAt
        });
        database.Organizations.Add(new OrganizationModel
        {
            Id = organizationId,
            TenantId = tenantId,
            Name = $"Secondary organization {suffix}",
            Slug = $"secondary-{suffix}",
            IsDefault = true,
            IsActive = true,
            CreatedAt = createdAt
        });
        database.Locations.Add(new LocationModel
        {
            Id = locationId,
            TenantId = tenantId,
            OrganizationId = organizationId,
            Name = $"Secondary location {suffix}",
            Slug = "default",
            TimeZoneId = "Europe/Stockholm",
            IsDefault = true,
            IsActive = true,
            CreatedAt = createdAt
        });
        database.Categories.Add(new CategoryModel
        {
            Id = categoryId,
            TenantId = tenantId,
            OrganizationId = organizationId,
            Name = $"Secondary category {suffix}"
        });
        database.Services.Add(new ServiceModel
        {
            Id = serviceId,
            TenantId = tenantId,
            OrganizationId = organizationId,
            CategoryId = categoryId,
            Name = serviceName,
            Description = "Synthetic cross-tenant security fixture.",
            Duration = TimeSpan.FromMinutes(30),
            Price = 500m
        });

        if (includeAdminMembership)
        {
            database.OrganizationMemberships.Add(new OrganizationMembershipModel
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                OrganizationId = organizationId,
                UserId = admin.Id,
                Role = OrganizationMembershipRole.Administrator,
                IsActive = true,
                CreatedAt = createdAt
            });
        }

        await database.SaveChangesAsync();
        return new SecondaryCatalogScenario(
            tenantId,
            organizationId,
            locationId,
            categoryId,
            serviceId,
            serviceName,
            admin.Id);
    }

    private async Task<string> GenerateAccessTokenAsync(string email)
    {
        using var scope = _factory!.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var tokenGenerator = scope.ServiceProvider.GetRequiredService<IJwtTokenGenerator>();
        var user = await userManager.FindByEmailAsync(email)
            ?? throw new InvalidOperationException($"The expected test user {email} was not found.");
        var roles = await userManager.GetRolesAsync(user);
        return await tokenGenerator.GenerateToken(user.Id, user.Email, roles);
    }

    private sealed record SecondaryCatalogScenario(
        Guid TenantId,
        Guid OrganizationId,
        Guid LocationId,
        Guid CategoryId,
        Guid ServiceId,
        string ServiceName,
        string AdminUserId);
}
