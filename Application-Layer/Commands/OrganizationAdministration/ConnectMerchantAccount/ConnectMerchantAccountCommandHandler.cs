using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;
using Microsoft.Extensions.Configuration;

namespace Application_Layer.Commands.OrganizationAdministration.ConnectMerchantAccount;

/// <summary>
/// ADR 0005: skapar klinikens anslutna konto om det saknas och returnerar
/// Stripes registreringslänk. Kontot skapas tomt — kliniken lämnar sina
/// uppgifter direkt till Stripe, aldrig till oss.
/// </summary>
public sealed class ConnectMerchantAccountCommandHandler
    : IRequestHandler<ConnectMerchantAccountCommand, OperationResult<MerchantOnboardingLinkDTO>>
{
    private readonly IOrganizationAdministrationAuthorizationService _authorization;
    private readonly IOrganizationAdministrationRepository _organizations;
    private readonly IMerchantAccountRepository _merchantAccounts;
    private readonly IStripeConnectService _connect;
    private readonly IAuditEventWriter _audit;
    private readonly IConfiguration _configuration;

    public ConnectMerchantAccountCommandHandler(
        IOrganizationAdministrationAuthorizationService authorization,
        IOrganizationAdministrationRepository organizations,
        IMerchantAccountRepository merchantAccounts,
        IStripeConnectService connect,
        IAuditEventWriter audit,
        IConfiguration configuration)
    {
        _authorization = authorization;
        _organizations = organizations;
        _merchantAccounts = merchantAccounts;
        _connect = connect;
        _audit = audit;
        _configuration = configuration;
    }

    public async Task<OperationResult<MerchantOnboardingLinkDTO>> Handle(
        ConnectMerchantAccountCommand request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageOrganization();

        if (!_connect.IsConfigured)
        {
            return OperationResult<MerchantOnboardingLinkDTO>.Failure(
                "Betalningar är inte påslagna för den här installationen.",
                OperationFailureType.Validation);
        }

        var organization = await _organizations.GetOrganizationAsync(cancellationToken);
        if (organization is null)
        {
            return OperationResult<MerchantOnboardingLinkDTO>.Failure(
                "Verksamheten kunde inte hittas.", OperationFailureType.NotFound);
        }

        var merchantAccount = await _merchantAccounts.GetForCurrentOrganizationAsync();
        if (merchantAccount is null)
        {
            // Ett avbrutet försök ska kunna återupptas, så kontot skapas en gång
            // och återanvänds — varje ny registreringslänk pekar på samma konto.
            var stripeAccountId = await _connect.CreateStandardAccountAsync(
                organization.Name,
                organization.ContactEmail,
                _configuration["Stripe:ConnectCountry"] ?? "SE",
                cancellationToken);

            merchantAccount = new MerchantAccountModel
            {
                Id = Guid.NewGuid(),
                StripeAccountId = stripeAccountId,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow,
            };

            _audit.StageMandatory(new AuditEventDraft(
                AuditActions.MerchantAccountConnected,
                AuditTargetTypes.MerchantAccount,
                merchantAccount.Id.ToString(),
                AuditOutcome.Success,
                AuditMetadata.MerchantStatus(false, false, false)));
            await _merchantAccounts.AddAsync(merchantAccount);
        }

        var appBaseUrl = (_configuration["Notifications:AppBaseUrl"] ?? string.Empty).TrimEnd('/');
        var onboardingUrl = await _connect.CreateOnboardingLinkAsync(
            merchantAccount.StripeAccountId,
            returnUrl: $"{appBaseUrl}/admin/betalningar?klart=1",
            refreshUrl: $"{appBaseUrl}/admin/betalningar?fornya=1",
            cancellationToken);

        return OperationResult<MerchantOnboardingLinkDTO>.Success(
            new MerchantOnboardingLinkDTO { OnboardingUrl = onboardingUrl });
    }
}

/// <summary>
/// ADR 0005: Stripe avgör när kliniken får ta betalt. Den här läser om deras
/// bedömning — vi härleder den aldrig själva och kan inte påskynda den.
/// </summary>
public sealed class RefreshMerchantAccountCommandHandler
    : IRequestHandler<RefreshMerchantAccountCommand, OperationResult<MerchantAccountStatusDTO>>
{
    private readonly IOrganizationAdministrationAuthorizationService _authorization;
    private readonly IMerchantAccountRepository _merchantAccounts;
    private readonly IStripeConnectService _connect;
    private readonly IAuditEventWriter _audit;

    public RefreshMerchantAccountCommandHandler(
        IOrganizationAdministrationAuthorizationService authorization,
        IMerchantAccountRepository merchantAccounts,
        IStripeConnectService connect,
        IAuditEventWriter audit)
    {
        _authorization = authorization;
        _merchantAccounts = merchantAccounts;
        _connect = connect;
        _audit = audit;
    }

    public async Task<OperationResult<MerchantAccountStatusDTO>> Handle(
        RefreshMerchantAccountCommand request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageOrganization();

        var merchantAccount = await _merchantAccounts.GetForCurrentOrganizationAsync();
        if (merchantAccount is null)
        {
            return OperationResult<MerchantAccountStatusDTO>.Success(
                MerchantAccountProjection.ToStatus(null));
        }

        var status = await _connect.GetAccountStatusAsync(
            merchantAccount.StripeAccountId, cancellationToken);

        // Kan Stripe inte läsas behåller vi den status vi har. Att gissa "klar"
        // vore att släppa på betalningar utan täckning.
        if (status is not null && MerchantAccountProjection.ApplyStatus(merchantAccount, status))
        {
            _audit.StageMandatory(new AuditEventDraft(
                AuditActions.MerchantAccountStatusChanged,
                AuditTargetTypes.MerchantAccount,
                merchantAccount.Id.ToString(),
                AuditOutcome.Success,
                AuditMetadata.MerchantStatus(
                    status.ChargesEnabled, status.PayoutsEnabled, status.DetailsSubmitted)));
            await _merchantAccounts.UpdateAsync(merchantAccount);
        }

        return OperationResult<MerchantAccountStatusDTO>.Success(
            MerchantAccountProjection.ToStatus(merchantAccount));
    }
}
