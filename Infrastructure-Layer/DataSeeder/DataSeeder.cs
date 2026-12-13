using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Infrastructure_Layer.Identity;
using Infrastructure_Layer.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.DataSeeder
{
    public class DataSeeder
    {
        private readonly RoleManager<IdentityRole> _roleManager;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly ElsaBeautyDbContext _context;
        private readonly DeploymentProvisioner _provisioner;

        /// <summary>
        /// ADR 0023: driftsättningens klinik, upplöst en gång per körning. Seedern
        /// får aldrig skriva mot en inkompilerad identitet — då hamnar demodata och
        /// administratörens medlemskap hos en klinik som inte finns i en ny
        /// driftsättning.
        /// </summary>
        private ProvisionedScope _scope = null!;

        public DataSeeder(
            RoleManager<IdentityRole> roleManager,
            UserManager<ApplicationUser> userManager,
            ElsaBeautyDbContext context,
            DeploymentProvisioner provisioner)
        {
            _roleManager = roleManager;
            _userManager = userManager;
            _context = context;
            _provisioner = provisioner;
        }

        // Nya seedbilder använder blob-referenser. Befintliga publika bild-URL:er
        // är kompatibilitetsdata som tillhör kliniken och får inte skrivas över.
        private static readonly Dictionary<Guid, string> ServiceImageBlobPaths = new()
        {
            [Guid.Parse("78BD2011-7143-4344-A909-03D533B1E99E")] = "images/services/c51afadc-460c-4901-8292-1f98c58cb355.png",
            [Guid.Parse("9C3A162A-C74C-42E1-A8F7-42E2A7379720")] = "images/services/91581ea5-8ce9-4f00-8dc1-20f88eac78ae.png",
            [Guid.Parse("8FFA1DB5-0965-4EC2-8C89-4459C9ACFDB1")] = "images/services/5565f6e4-51d3-4a78-9954-88d60bfaa585.png",
            [Guid.Parse("067FD02F-7BCE-4ECD-8C18-C0E8045FDD42")] = "images/services/2524f7e4-cceb-41cd-88bc-0a3d2c222d29.png",
            [Guid.Parse("BE9909FB-D2BF-4A90-B5A8-D8259489ED5F")] = "images/services/e6e0f306-3093-477b-9e0b-21be10b6c5b8.png",
            [Guid.Parse("E606735E-4248-4898-9FF5-DE847C9FA8CB")] = "images/services/c39355a4-2709-4484-b2fe-1857cd6543ab.png",
            [Guid.Parse("D08C2D95-9199-4C97-94DF-F38B144241EB")] = "images/services/4d405cc9-319a-43a4-a4c4-d4f52ff6a8f3.png",
        };

        public async Task SeedAsync()
        {
            _scope = await _provisioner.EnsureProvisionedAsync();

            var roles = new[] { "Admin", "Customer", "Employee" };
            foreach (var role in roles)
            {
                if (!await _roleManager.RoleExistsAsync(role))
                {
                    await _roleManager.CreateAsync(new IdentityRole(role));
                }
            }

            var adminEmail = "admin@elsabeauty.se";
            if (await _userManager.FindByEmailAsync(adminEmail) == null)
            {
                var adminUser = new ApplicationUser
                {
                    UserName = adminEmail,
                    Email = adminEmail,
                    FirstName = "Elsa",
                    LastName = "Admin",
                    PhoneNumber = "0701234567",
                    EmailConfirmed = true
                };
                var result = await _userManager.CreateAsync(adminUser, "Password123!");

                if (result.Succeeded)
                {
                    await _userManager.AddToRoleAsync(adminUser, "Admin");
                }
            }

            var employeeEmail = "employee@elsabeauty.se";
            if (await _userManager.FindByEmailAsync(employeeEmail) == null)
            {
                var employeeUser = new ApplicationUser
                {
                    UserName = employeeEmail,
                    Email = employeeEmail,
                    FirstName = "Emma",
                    LastName = "Andersson",
                    PhoneNumber = "0709876543",
                    EmailConfirmed = true
                };
                var result = await _userManager.CreateAsync(employeeUser, "Password123!");

                if (result.Succeeded)
                {
                    await _userManager.AddToRoleAsync(employeeUser, "Employee");
                }
            }

            var customerEmail = "customer@elsabeauty.se";
            if (await _userManager.FindByEmailAsync(customerEmail) == null)
            {
                var customerUser = new ApplicationUser
                {
                    UserName = customerEmail,
                    Email = customerEmail,
                    FirstName = "Karin",
                    LastName = "Karlsson",
                    PhoneNumber = "0705555555",
                    EmailConfirmed = true
                };
                var result = await _userManager.CreateAsync(customerUser, "Password123!");

                if (result.Succeeded)
                {
                    await _userManager.AddToRoleAsync(customerUser, "Customer");
                }
            }

            if (!_context.EmployeeSchedules.Any())
            {
                var employee = await _userManager.FindByEmailAsync(employeeEmail);
                if (employee != null)
                {
                    var weekdays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
                    var schedules = weekdays.Select(day => new EmployeeScheduleModel
                    {
                        Id = Guid.NewGuid(),
                        TenantId = _scope.TenantId,
                        OrganizationId = _scope.OrganizationId,
                        LocationId = _scope.LocationId,
                        EmployeeId = employee.Id,
                        DayOfWeek = day,
                        StartTime = new TimeSpan(9, 0, 0),
                        EndTime = new TimeSpan(17, 0, 0)
                    }).ToList();

                    _context.EmployeeSchedules.AddRange(schedules);
                    await _context.SaveChangesAsync();
                }
            }

            await EnsureLegacyMembershipsAsync();

            if (!_context.Categories.Any())
            {
                var categories = new List<CategoryModel>
                {
                    new CategoryModel { Id = Guid.NewGuid(), Name = "Fillers" },
                    new CategoryModel { Id = Guid.NewGuid(), Name = "Botox" },
                    new CategoryModel { Id = Guid.NewGuid(), Name = "Microneedling" },
                    new CategoryModel { Id = Guid.NewGuid(), Name = "Laser Treatments" },
                };

                // ADR 0023: kliniken sätts uttryckligen. Tidigare fylldes den i av
                // ett defaultvärde i databasen, vilket dolde att seedern aldrig
                // angav vem raderna tillhörde.
                foreach (var category in categories)
                {
                    category.TenantId = _scope.TenantId;
                    category.OrganizationId = _scope.OrganizationId;
                }

                _context.Categories.AddRange(categories);
                await _context.SaveChangesAsync();

                var services = new List<ServiceModel>
                {
                    new ServiceModel
                    {
                        Id = Guid.Parse("78BD2011-7143-4344-A909-03D533B1E99E"),
                        Name = "Läppfillers 1 ml",
                        Description = "En behandling för att ge volym och form till läpparna med 1 ml fillers.",
                        Duration = TimeSpan.FromMinutes(30),
                        Price = 2500.00m,
                        CategoryId = categories.First(c => c.Name == "Fillers").Id
                    },
                    new ServiceModel
                    {
                        Id = Guid.Parse("9C3A162A-C74C-42E1-A8F7-42E2A7379720"),
                        Name = "Läppfillers - 0.5 ml",
                        Description = "En lätt volymökning med 0.5 ml fillers för en naturlig look.",
                        Duration = TimeSpan.FromMinutes(20),
                        Price = 1500.00m,
                        CategoryId = categories.First(c => c.Name == "Fillers").Id
                    },
                    new ServiceModel
                    {
                        Id = Guid.Parse("8FFA1DB5-0965-4EC2-8C89-4459C9ACFDB1"),
                        Name = "Botox Panna",
                        Description = "En behandling för att reducera linjer och rynkor i pannan.",
                        Duration = TimeSpan.FromMinutes(20),
                        Price = 2000.00m,
                        CategoryId = categories.First(c => c.Name == "Botox").Id
                    },
                    new ServiceModel
                    {
                        Id = Guid.Parse("067FD02F-7BCE-4ECD-8C18-C0E8045FDD42"),
                        Name = "Hyalase (Borttagning av Fillers)",
                        Description = "En behandling för att lösa upp oönskade fillers.",
                        Duration = TimeSpan.FromMinutes(20),
                        Price = 2000.00m,
                        CategoryId = categories.First(c => c.Name == "Fillers").Id
                    },
                    new ServiceModel
                    {
                        Id = Guid.Parse("BE9909FB-D2BF-4A90-B5A8-D8259489ED5F"),
                        Name = "Botox Käklinje",
                        Description = "Botox i käkmuskulaturen för att lindra tandgnissling.",
                        Duration = TimeSpan.FromMinutes(30),
                        Price = 2500.00m,
                        CategoryId = categories.First(c => c.Name == "Botox").Id
                    },
                    new ServiceModel
                    {
                        Id = Guid.Parse("E606735E-4248-4898-9FF5-DE847C9FA8CB"),
                        Name = "Microneedling Ansikte",
                        Description = "Behandling som förbättrar hudens struktur genom små nålstick.",
                        Duration = TimeSpan.FromMinutes(60),
                        Price = 1800.00m,
                        CategoryId = categories.First(c => c.Name == "Microneedling").Id
                    },
                    new ServiceModel
                    {
                        Id = Guid.Parse("D08C2D95-9199-4C97-94DF-F38B144241EB"),
                        Name = "Botox Kråksparkar",
                        Description = "Behandling för att minska rynkor runt ögonen med botox.",
                        Duration = TimeSpan.FromMinutes(15),
                        Price = 1800.00m,
                        CategoryId = categories.First(c => c.Name == "Botox").Id
                    }
                };

                foreach (var service in services)
                {
                    service.TenantId = _scope.TenantId;
                    service.OrganizationId = _scope.OrganizationId;

                    if (ServiceImageBlobPaths.TryGetValue(service.Id, out var blobPath))
                    {
                        service.ImageUrl = blobPath;
                    }
                }

                _context.Services.AddRange(services);
                await _context.SaveChangesAsync();
            }

            await NormalizeLegacyImageUrlsAsync();
            await EnsureLegacyEligibilityAsync();
        }

        /// <summary>
        /// Idempotent ADR 0012-backfill för färska databaser: varje aktiv Location
        /// Employee blir bokningsbar för varje Elsa-behandling, så nuvarande
        /// beteende bevaras exakt. Befintliga databaser täcks av migrationens
        /// SQL-backfill; denna metod fyller bara luckor.
        /// </summary>
        private async Task EnsureLegacyEligibilityAsync()
        {
            var employeeIds = await _context.LocationMemberships
                .Where(membership =>
                    membership.LocationId == _scope.LocationId &&
                    membership.Role == LocationMembershipRole.Employee &&
                    membership.IsActive)
                .Select(membership => membership.UserId)
                .ToListAsync();
            var serviceIds = await _context.Services
                .Where(service =>
                    service.TenantId == _scope.TenantId &&
                    service.OrganizationId == _scope.OrganizationId)
                .Select(service => service.Id)
                .ToListAsync();
            var existing = await _context.EmployeeServiceEligibilities
                .Where(eligibility => eligibility.LocationId == _scope.LocationId)
                .Select(eligibility => new { eligibility.EmployeeId, eligibility.ServiceId })
                .ToListAsync();
            var existingPairs = existing
                .Select(pair => (pair.EmployeeId, pair.ServiceId))
                .ToHashSet();

            var createdAt = DateTime.UtcNow;
            foreach (var employeeId in employeeIds)
            {
                foreach (var serviceId in serviceIds)
                {
                    if (existingPairs.Contains((employeeId, serviceId)))
                    {
                        continue;
                    }

                    _context.EmployeeServiceEligibilities.Add(new EmployeeServiceEligibilityModel
                    {
                        Id = Guid.NewGuid(),
                        TenantId = _scope.TenantId,
                        OrganizationId = _scope.OrganizationId,
                        LocationId = _scope.LocationId,
                        EmployeeId = employeeId,
                        ServiceId = serviceId,
                        IsActive = true,
                        CreatedAt = createdAt
                    });
                }
            }

            await _context.SaveChangesAsync();
        }

        private async Task EnsureLegacyMembershipsAsync()
        {
            var createdAt = DateTime.UtcNow;
            var admins = await _userManager.GetUsersInRoleAsync("Admin");

            foreach (var admin in admins)
            {
                if (!await _context.TenantMemberships.AnyAsync(membership =>
                        membership.TenantId == _scope.TenantId && membership.UserId == admin.Id))
                {
                    _context.TenantMemberships.Add(new TenantMembershipModel
                    {
                        Id = Guid.NewGuid(),
                        TenantId = _scope.TenantId,
                        UserId = admin.Id,
                        Role = TenantMembershipRole.Owner,
                        IsActive = true,
                        CreatedAt = createdAt
                    });
                }

                if (!await _context.OrganizationMemberships.AnyAsync(membership =>
                        membership.OrganizationId == _scope.OrganizationId && membership.UserId == admin.Id))
                {
                    _context.OrganizationMemberships.Add(new OrganizationMembershipModel
                    {
                        Id = Guid.NewGuid(),
                        TenantId = _scope.TenantId,
                        OrganizationId = _scope.OrganizationId,
                        UserId = admin.Id,
                        Role = OrganizationMembershipRole.Administrator,
                        IsActive = true,
                        CreatedAt = createdAt
                    });
                }

                if (!await _context.LocationMemberships.AnyAsync(membership =>
                        membership.LocationId == _scope.LocationId && membership.UserId == admin.Id))
                {
                    _context.LocationMemberships.Add(new LocationMembershipModel
                    {
                        Id = Guid.NewGuid(),
                        TenantId = _scope.TenantId,
                        OrganizationId = _scope.OrganizationId,
                        LocationId = _scope.LocationId,
                        UserId = admin.Id,
                        Role = LocationMembershipRole.Employee,
                        IsActive = true,
                        CreatedAt = createdAt
                    });
                }
            }

            await _context.SaveChangesAsync();

            var employees = await _userManager.GetUsersInRoleAsync("Employee");
            foreach (var employee in employees)
            {
                if (await _context.LocationMemberships.AnyAsync(membership =>
                        membership.LocationId == _scope.LocationId && membership.UserId == employee.Id))
                {
                    continue;
                }

                _context.LocationMemberships.Add(new LocationMembershipModel
                {
                    Id = Guid.NewGuid(),
                    TenantId = _scope.TenantId,
                    OrganizationId = _scope.OrganizationId,
                    LocationId = _scope.LocationId,
                    UserId = employee.Id,
                    Role = LocationMembershipRole.Employee,
                    IsActive = true,
                    CreatedAt = createdAt
                });
            }

            await _context.SaveChangesAsync();
        }

        /// <summary>
        /// Rätta endast den tidigare lokala seederns exakta Azurite-adresser.
        /// En känd tjänsts identitet ger aldrig rätt att ersätta klinikens egen
        /// bild: externa URL:er, andra objekt och okända referenser bevaras ordagrant.
        /// </summary>
        private async Task NormalizeLegacyImageUrlsAsync()
        {
            var seedIds = ServiceImageBlobPaths.Keys.ToArray();
            var legacyServices = await _context.Services
                .Where(service =>
                    service.TenantId == _scope.TenantId &&
                    service.OrganizationId == _scope.OrganizationId &&
                    seedIds.Contains(service.Id))
                .ToListAsync();

            var changed = false;
            foreach (var service in legacyServices)
            {
                if (ServiceImageBlobPaths.TryGetValue(service.Id, out var blobPath) &&
                    IsHistoricalAzuriteSeedUrl(service.ImageUrl, blobPath))
                {
                    service.ImageUrl = blobPath;
                    changed = true;
                }
            }

            if (changed)
            {
                await _context.SaveChangesAsync();
            }
        }

        private static bool IsHistoricalAzuriteSeedUrl(string reference, string expectedBlobPath) =>
            Uri.TryCreate(reference, UriKind.Absolute, out var uri) &&
            uri.IsWellFormedOriginalString() &&
            uri.Scheme == Uri.UriSchemeHttp &&
            uri.Host == "127.0.0.1" &&
            uri.Port == 10000 &&
            string.IsNullOrEmpty(uri.UserInfo) &&
            string.IsNullOrEmpty(uri.Fragment) &&
            string.Equals(uri.AbsolutePath, $"/devstoreaccount1/{expectedBlobPath}", StringComparison.Ordinal) &&
            (string.Equals(reference, $"http://127.0.0.1:10000/devstoreaccount1/{expectedBlobPath}", StringComparison.Ordinal) ||
             reference.StartsWith($"http://127.0.0.1:10000/devstoreaccount1/{expectedBlobPath}?", StringComparison.Ordinal));
    }
}
