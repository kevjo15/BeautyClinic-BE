using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Database;

/// <summary>
/// ADR 0022. Båda tabellerna är nya och rör inga befintliga kolumner.
/// Scope-kolumnerna är obligatoriska: en gästsession utan känd Tenant,
/// Organization och Location får inte existera.
/// </summary>
internal static class GuestBookingModelConfiguration
{
    public static void ConfigureGuestBooking(this ModelBuilder builder)
    {
        builder.Entity<GuestBookingSessionModel>(session =>
        {
            session.ToTable("GuestBookingSessions");
            session.HasKey(model => model.Id);

            session.Property(model => model.EmployeeId).HasMaxLength(450).IsRequired();
            session.Property(model => model.FirstName).HasMaxLength(100).IsRequired();
            session.Property(model => model.LastName).HasMaxLength(100).IsRequired();
            session.Property(model => model.Email).HasMaxLength(254).IsRequired();
            session.Property(model => model.NormalizedEmail).HasMaxLength(254).IsRequired();
            session.Property(model => model.PhoneNumber).HasMaxLength(32);
            session.Property(model => model.NormalizedPhoneNumber).HasMaxLength(32);
            session.Property(model => model.CodeHash).HasMaxLength(200).IsRequired();
            session.Property(model => model.CreatedAtUtc).IsRequired();
            session.Property(model => model.UpdatedAtUtc).IsRequired();

            // Uppslag sker alltid på Id inom aktuell scope; tidsindexet finns för
            // en framtida gallring (retention är fortfarande en öppen ADR 0011-fråga).
            session.HasIndex(model => new { model.TenantId, model.OrganizationId, model.ExpiresAtUtc });

            session.HasOne<LocationModel>()
                .WithMany()
                .HasForeignKey(model => new { model.TenantId, model.OrganizationId, model.LocationId })
                .HasPrincipalKey(model => new { model.TenantId, model.OrganizationId, model.Id })
                .OnDelete(DeleteBehavior.Restrict);

            // Medvetet ingen främmande nyckel mot Services: en påbörjad
            // verifiering är ett tillfälligt utkast och får inte blockera
            // administration av behandlingar. Tjänsten valideras om både när
            // sessionen startar och när bokningen slutförs, så en borttagen
            // behandling faller ut som ett vanligt hittades-inte-svar.
        });

        builder.Entity<BookingManagementGrantModel>(grant =>
        {
            grant.ToTable("BookingManagementGrants");
            grant.HasKey(model => model.Id);

            grant.Property(model => model.TokenHash).HasMaxLength(200).IsRequired();
            grant.Property(model => model.CreatedAtUtc).IsRequired();

            // Uppslaget sker på hashen. Unikt så att två grant aldrig kan dela token.
            grant.HasIndex(model => model.TokenHash).IsUnique();
            grant.HasIndex(model => new { model.TenantId, model.OrganizationId, model.BookingId });

            grant.HasOne<LocationModel>()
                .WithMany()
                .HasForeignKey(model => new { model.TenantId, model.OrganizationId, model.LocationId })
                .HasPrincipalKey(model => new { model.TenantId, model.OrganizationId, model.Id })
                .OnDelete(DeleteBehavior.Restrict);

            grant.HasOne<BookingModel>()
                .WithMany()
                .HasForeignKey(model => model.BookingId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
