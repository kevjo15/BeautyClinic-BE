using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Identity;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Database;

/// <summary>
/// ADR 0005. Två nya tabeller; inga befintliga kolumner ändras. Det globala
/// <c>ApplicationUser.StripeCustomerId</c> blir oanvänt men lämnas kvar tills
/// migrationerna slås ihop (ADR 0023), så den här ändringen är rent additiv.
/// </summary>
internal static class MerchantModelConfiguration
{
    public static void ConfigureMerchantAccounts(this ModelBuilder builder)
    {
        builder.Entity<MerchantAccountModel>(merchant =>
        {
            merchant.ToTable("MerchantAccounts");
            merchant.HasKey(model => model.Id);

            merchant.Property(model => model.StripeAccountId).HasMaxLength(255).IsRequired();
            merchant.Property(model => model.CreatedAtUtc).IsRequired();
            merchant.Property(model => model.UpdatedAtUtc).IsRequired();
            merchant.Ignore(model => model.CanAcceptPayments);

            // En organisation har exakt ett betalkonto, och ett Stripe-konto hör
            // till exakt en organisation. Båda riktningarna måste vara omöjliga
            // att bryta — annars kan en betalning hamna i fel kliniks bokföring.
            merchant.HasIndex(model => new { model.TenantId, model.OrganizationId }).IsUnique();
            merchant.HasIndex(model => model.StripeAccountId).IsUnique();

            merchant.HasOne<OrganizationModel>()
                .WithMany()
                .HasForeignKey(model => new { model.TenantId, model.OrganizationId })
                .HasPrincipalKey(model => new { model.TenantId, model.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<PaymentCustomerModel>(customer =>
        {
            customer.ToTable("PaymentCustomers");
            customer.HasKey(model => model.Id);

            customer.Property(model => model.UserId).HasMaxLength(450).IsRequired();
            customer.Property(model => model.StripeCustomerId).HasMaxLength(255).IsRequired();
            customer.Property(model => model.CreatedAtUtc).IsRequired();

            // Samma person får en egen customer per klinik — kortet ligger på
            // klinikens konto, så en delad rad över organisationer vore fel.
            customer.HasIndex(model => new { model.TenantId, model.OrganizationId, model.UserId })
                .IsUnique();

            customer.HasOne<OrganizationModel>()
                .WithMany()
                .HasForeignKey(model => new { model.TenantId, model.OrganizationId })
                .HasPrincipalKey(model => new { model.TenantId, model.Id })
                .OnDelete(DeleteBehavior.Restrict);

            customer.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(model => model.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
