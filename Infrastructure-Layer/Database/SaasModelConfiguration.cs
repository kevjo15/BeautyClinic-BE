using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Identity;
using Infrastructure_Layer.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure_Layer.Database;

internal static class SaasModelConfiguration
{
    public static void ConfigureSaasFoundation(this ModelBuilder builder)
    {
        ConfigureHierarchy(builder);
        ConfigureMemberships(builder);
        ConfigureCustomerRecords(builder);

        ConfigureOrganizationScope<CategoryModel>(builder);
        ConfigureOrganizationScope<ServiceModel>(builder);
        ConfigureLocationScope<BookingModel>(builder);
        ConfigureLocationScope<EmployeeScheduleModel>(builder);
        ConfigureLocationScope<EmployeeWorkDayModel>(builder);
        ConfigureOrganizationScope<ConversationModel>(builder);
        ConfigureOrganizationScope<NotificationModel>(builder);
    }

    private static void ConfigureCustomerRecords(ModelBuilder builder)
    {
        builder.Entity<CustomerRecordModel>(customer =>
        {
            customer.ToTable("CustomerRecords");
            customer.HasKey(model => model.Id);
            customer.HasAlternateKey(model => new
            {
                model.TenantId,
                model.OrganizationId,
                model.Id
            });
            customer.Property(model => model.FirstName).HasMaxLength(100).IsRequired();
            customer.Property(model => model.LastName).HasMaxLength(100).IsRequired();
            customer.Property(model => model.Email).HasMaxLength(254);
            customer.Property(model => model.PhoneNumber).HasMaxLength(32);
            customer.Property(model => model.NormalizedEmail).HasMaxLength(254);
            customer.Property(model => model.NormalizedPhoneNumber).HasMaxLength(32);
            customer.Property(model => model.LinkedUserId).HasMaxLength(450);
            customer.Property(model => model.CreatedAtUtc).IsRequired();
            customer.Property(model => model.UpdatedAtUtc).IsRequired();
            customer.HasIndex(model => new { model.TenantId, model.OrganizationId, model.LastName, model.FirstName });
            customer.HasIndex(model => new { model.TenantId, model.OrganizationId, model.NormalizedEmail });
            customer.HasIndex(model => new { model.TenantId, model.OrganizationId, model.NormalizedPhoneNumber });
            customer.HasIndex(model => new { model.TenantId, model.OrganizationId, model.LinkedUserId })
                .IsUnique()
                .HasFilter("[LinkedUserId] IS NOT NULL");

            customer.HasOne<TenantModel>()
                .WithMany()
                .HasForeignKey(model => model.TenantId)
                .OnDelete(DeleteBehavior.Restrict);
            customer.HasOne<OrganizationModel>()
                .WithMany()
                .HasForeignKey(model => new { model.TenantId, model.OrganizationId })
                .HasPrincipalKey(model => new { model.TenantId, model.Id })
                .OnDelete(DeleteBehavior.Restrict);
            customer.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(model => model.LinkedUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureHierarchy(ModelBuilder builder)
    {
        builder.Entity<TenantModel>(tenant =>
        {
            tenant.HasKey(model => model.Id);
            tenant.Property(model => model.Name).HasMaxLength(200).IsRequired();
            tenant.Property(model => model.Slug).HasMaxLength(100).IsRequired();
            tenant.HasIndex(model => model.Slug).IsUnique();

            // ADR 0023: ingen klinik seedas via HasData. Driftsättningens klinik
            // skapas av DeploymentProvisioner utifrån konfigurationen, så ingen
            // kunds identitet ligger inbakad i en migration.
        });

        builder.Entity<OrganizationModel>(organization =>
        {
            organization.HasKey(model => model.Id);
            organization.HasAlternateKey(model => new { model.TenantId, model.Id });
            organization.Property(model => model.Name).HasMaxLength(200).IsRequired();
            organization.Property(model => model.Slug).HasMaxLength(100).IsRequired();
            organization.Property(model => model.LogoPath).HasMaxLength(500);
            organization.Property(model => model.PrimaryColor)
                .HasMaxLength(7)
                .HasDefaultValue("#8E3F58")
                .IsRequired();
            organization.Property(model => model.AccentColor)
                .HasMaxLength(7)
                .HasDefaultValue("#C25E76")
                .IsRequired();
            organization.Property(model => model.ContactEmail).HasMaxLength(254);
            organization.Property(model => model.ContactPhone).HasMaxLength(32);
            organization.Property(model => model.WebsiteUrl).HasMaxLength(500);
            organization.HasIndex(model => new { model.TenantId, model.Slug }).IsUnique();
            organization.HasIndex(model => new { model.TenantId, model.IsDefault })
                .IsUnique()
                .HasFilter("[IsDefault] = 1");
            organization.HasOne(model => model.Tenant)
                .WithMany(model => model.Organizations)
                .HasForeignKey(model => model.TenantId)
                .OnDelete(DeleteBehavior.Restrict);

        });

        builder.Entity<LocationModel>(location =>
        {
            location.HasKey(model => model.Id);
            location.HasAlternateKey(model => new { model.TenantId, model.OrganizationId, model.Id });
            location.Property(model => model.Name).HasMaxLength(200).IsRequired();
            location.Property(model => model.Slug).HasMaxLength(100).IsRequired();
            location.Property(model => model.TimeZoneId).HasMaxLength(100).IsRequired();
            location.Property(model => model.AddressLine1).HasMaxLength(200);
            location.Property(model => model.AddressLine2).HasMaxLength(200);
            location.Property(model => model.PostalCode).HasMaxLength(20);
            location.Property(model => model.City).HasMaxLength(100);
            location.Property(model => model.CountryCode).HasMaxLength(2);
            location.Property(model => model.ContactEmail).HasMaxLength(254);
            location.Property(model => model.ContactPhone).HasMaxLength(32);
            location.Property(model => model.VisitInstructions).HasMaxLength(1000);
            location.HasIndex(model => new { model.OrganizationId, model.Slug }).IsUnique();
            location.HasIndex(model => new { model.OrganizationId, model.IsDefault })
                .IsUnique()
                .HasFilter("[IsDefault] = 1");
            location.HasOne(model => model.Tenant)
                .WithMany()
                .HasForeignKey(model => model.TenantId)
                .OnDelete(DeleteBehavior.Restrict);
            location.HasOne(model => model.Organization)
                .WithMany(model => model.Locations)
                .HasForeignKey(model => new { model.TenantId, model.OrganizationId })
                .HasPrincipalKey(model => new { model.TenantId, model.Id })
                .OnDelete(DeleteBehavior.Restrict);

        });
    }

    private static void ConfigureMemberships(ModelBuilder builder)
    {
        builder.Entity<TenantMembershipModel>(membership =>
        {
            membership.HasKey(model => model.Id);
            ConfigureMembershipCommon(membership);
            membership.Property(model => model.Role).HasConversion<string>().HasMaxLength(32);
            membership.HasIndex(model => new { model.TenantId, model.UserId }).IsUnique();
            membership.HasOne(model => model.Tenant)
                .WithMany(model => model.Memberships)
                .HasForeignKey(model => model.TenantId)
                .OnDelete(DeleteBehavior.Cascade);
            membership.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(model => model.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<OrganizationMembershipModel>(membership =>
        {
            membership.HasKey(model => model.Id);
            ConfigureMembershipCommon(membership);
            membership.Property(model => model.Role).HasConversion<string>().HasMaxLength(32);
            membership.HasIndex(model => new { model.OrganizationId, model.UserId }).IsUnique();
            membership.HasOne(model => model.Organization)
                .WithMany(model => model.Memberships)
                .HasForeignKey(model => new { model.TenantId, model.OrganizationId })
                .HasPrincipalKey(model => new { model.TenantId, model.Id })
                .OnDelete(DeleteBehavior.Cascade);
            membership.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(model => model.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<LocationMembershipModel>(membership =>
        {
            membership.HasKey(model => model.Id);
            ConfigureMembershipCommon(membership);
            membership.Property(model => model.Role).HasConversion<string>().HasMaxLength(32);
            membership.HasIndex(model => new { model.LocationId, model.UserId }).IsUnique();
            membership.HasOne(model => model.Location)
                .WithMany(model => model.Memberships)
                .HasForeignKey(model => new { model.TenantId, model.OrganizationId, model.LocationId })
                .HasPrincipalKey(model => new { model.TenantId, model.OrganizationId, model.Id })
                .OnDelete(DeleteBehavior.Cascade);
            membership.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(model => model.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    public static void ConfigureEmployeeServiceEligibility(this ModelBuilder builder)
    {
        builder.Entity<EmployeeServiceEligibilityModel>(eligibility =>
        {
            eligibility.ToTable("EmployeeServiceEligibilities");
            eligibility.HasKey(model => model.Id);
            eligibility.Property(model => model.EmployeeId).HasMaxLength(450).IsRequired();
            eligibility.Property(model => model.IsActive).IsRequired();
            eligibility.Property(model => model.CreatedAt).IsRequired();

            // En aktiv rad per (filial, anställd, behandling).
            eligibility.HasIndex(model => new { model.LocationId, model.EmployeeId, model.ServiceId })
                .IsUnique()
                .HasFilter("[IsActive] = 1");
            eligibility.HasIndex(model => new { model.TenantId, model.OrganizationId, model.LocationId, model.EmployeeId });

            eligibility.HasOne<LocationModel>()
                .WithMany()
                .HasForeignKey(model => new { model.TenantId, model.OrganizationId, model.LocationId })
                .HasPrincipalKey(model => new { model.TenantId, model.OrganizationId, model.Id })
                .OnDelete(DeleteBehavior.Cascade);
            // Cascade: eligibility är en grant, inte historik — att ta bort en
            // behandling ska inte blockeras av (eller lämna kvar) grants.
            eligibility.HasOne<ServiceModel>()
                .WithMany()
                .HasForeignKey(model => model.ServiceId)
                .OnDelete(DeleteBehavior.Cascade);
            eligibility.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(model => model.EmployeeId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    public static void ConfigureEmployeeAbsence(this ModelBuilder builder)
    {
        builder.Entity<EmployeeAbsenceModel>(absence =>
        {
            absence.ToTable("EmployeeAbsences");
            absence.HasKey(model => model.Id);
            absence.Property(model => model.EmployeeId).HasMaxLength(450).IsRequired();
            absence.Property(model => model.CreatedAt).IsRequired();
            absence.HasIndex(model => new
            {
                model.TenantId,
                model.OrganizationId,
                model.LocationId,
                model.EmployeeId,
                model.FromDate
            });

            absence.HasOne<LocationModel>()
                .WithMany()
                .HasForeignKey(model => new { model.TenantId, model.OrganizationId, model.LocationId })
                .HasPrincipalKey(model => new { model.TenantId, model.OrganizationId, model.Id })
                .OnDelete(DeleteBehavior.Cascade);
            absence.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(model => model.EmployeeId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureMembershipCommon<TMembership>(EntityTypeBuilder<TMembership> membership)
        where TMembership : class
    {
        membership.Property<string>(nameof(TenantMembershipModel.UserId))
            .HasMaxLength(450)
            .IsRequired();
        membership.Property<bool>(nameof(TenantMembershipModel.IsActive)).IsRequired();
        membership.Property<DateTime>(nameof(TenantMembershipModel.CreatedAt)).IsRequired();
    }

    private static void ConfigureOrganizationScope<TEntity>(ModelBuilder builder)
        where TEntity : class
    {
        var entity = builder.Entity<TEntity>();
        // ADR 0023: kliniken måste alltid anges. Ett defaultvärde skulle låta en
        // skrivning som glömt scopet se giltig ut och tyst hamna hos fel klinik.
        entity.Property<Guid>("TenantId").IsRequired();
        entity.Property<Guid>("OrganizationId").IsRequired();
        entity.HasIndex("TenantId", "OrganizationId");
        entity.HasOne<TenantModel>()
            .WithMany()
            .HasForeignKey("TenantId")
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<OrganizationModel>()
            .WithMany()
            .HasForeignKey("TenantId", "OrganizationId")
            .HasPrincipalKey(nameof(OrganizationModel.TenantId), nameof(OrganizationModel.Id))
            .OnDelete(DeleteBehavior.Restrict);
    }

    private static void ConfigureLocationScope<TEntity>(ModelBuilder builder)
        where TEntity : class
    {
        var entity = builder.Entity<TEntity>();
        // ADR 0023: se ConfigureOrganizationScope. Samma skäl, en nivå djupare.
        entity.Property<Guid>("TenantId").IsRequired();
        entity.Property<Guid>("OrganizationId").IsRequired();
        entity.Property<Guid>("LocationId").IsRequired();
        entity.HasIndex("TenantId", "OrganizationId", "LocationId");
        entity.HasOne<LocationModel>()
            .WithMany()
            .HasForeignKey("TenantId", "OrganizationId", "LocationId")
            .HasPrincipalKey(
                nameof(LocationModel.TenantId),
                nameof(LocationModel.OrganizationId),
                nameof(LocationModel.Id))
            .OnDelete(DeleteBehavior.Restrict);
    }
}
