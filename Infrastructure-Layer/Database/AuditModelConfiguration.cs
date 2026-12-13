using Domain_Layer.Models.SaaS;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Database;

internal static class AuditModelConfiguration
{
    public static void ConfigureAuditEvents(this ModelBuilder builder)
    {
        builder.Entity<AuditEventModel>(audit =>
        {
            audit.ToTable("AuditEvents");
            audit.HasKey(model => model.Id);
            audit.Property(model => model.Id).ValueGeneratedNever();
            audit.Property(model => model.ActorType).HasConversion<string>().HasMaxLength(20).IsRequired();
            audit.Property(model => model.ActorId).HasMaxLength(100);
            audit.Property(model => model.Action).HasMaxLength(100).IsRequired();
            audit.Property(model => model.TargetType).HasMaxLength(100).IsRequired();
            audit.Property(model => model.TargetId).HasMaxLength(100).IsRequired();
            audit.Property(model => model.Outcome).HasConversion<string>().HasMaxLength(20).IsRequired();
            audit.Property(model => model.CorrelationId).HasMaxLength(100);
            audit.Property(model => model.Metadata).HasMaxLength(2000);

            // Tenant-scoped reads plus a plain time index so a future
            // retention purge (period TBD, ADR 0011) stays cheap.
            audit.HasIndex(model => new { model.TenantId, model.OccurredAtUtc });
            audit.HasIndex(model => model.OccurredAtUtc);
        });
    }
}
