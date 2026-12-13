using Domain_Layer.Models.SaaS;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Database;

public static class NotificationOutboxConfiguration
{
    public static void ConfigureNotificationOutbox(this ModelBuilder builder)
    {
        builder.Entity<NotificationOutboxModel>(outbox =>
        {
            outbox.ToTable("NotificationOutbox");
            outbox.HasKey(model => model.Id);

            outbox.Property(model => model.Kind).HasMaxLength(50).IsRequired();
            outbox.Property(model => model.CreatedAtUtc).IsRequired();
            outbox.Property(model => model.AvailableAtUtc).IsRequired();
            outbox.Property(model => model.AttemptCount).IsRequired();

            // Felet är en driftsanteckning, inte ett meddelande. Hårt tak så att
            // ett långt leverantörssvar inte råkar bära in mottagaradressen.
            outbox.Property(model => model.LastError).HasMaxLength(300);

            // Ett enda uppslag används i drift: "vad ska skickas nu, här".
            outbox.HasIndex(model => new
            {
                model.TenantId,
                model.OrganizationId,
                model.LocationId,
                model.SentAtUtc,
                model.AbandonedAtUtc,
                model.AvailableAtUtc,
            });

            outbox.HasOne<LocationModel>()
                .WithMany()
                .HasForeignKey(model => new { model.TenantId, model.OrganizationId, model.LocationId })
                .HasPrincipalKey(model => new { model.TenantId, model.OrganizationId, model.Id })
                .OnDelete(DeleteBehavior.Restrict);

            // Medvetet ingen främmande nyckel mot Bookings: kön ska överleva att
            // bokningen försvinner. Ett utskick för en borttagen bokning läggs
            // åt sidan av avsändaren, inte av databasen.
        });
    }
}
