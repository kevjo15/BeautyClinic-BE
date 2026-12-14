using Application_Layer.Interfaces;
using Microsoft.Extensions.Logging;
using Stripe;

namespace Infrastructure_Layer.Services;

/// <summary>
/// ADR 0005: Connect Standard. Kontot ägs av kliniken och de har sin egen
/// Stripe-dashboard med intäkter och utbetalningar — därför bygger vi ingen
/// egen rapportering, vi länkar dit.
/// </summary>
public sealed class StripeConnectService : IStripeConnectService
{
    private readonly StripeClient _client;
    private readonly ILogger<StripeConnectService> _logger;

    public StripeConnectService(string secretKey, ILogger<StripeConnectService> logger)
    {
        _client = new StripeClient(secretKey);
        _logger = logger;
    }

    public bool IsConfigured => true;

    public async Task<string> CreateStandardAccountAsync(
        string organizationName,
        string? email,
        string countryCode,
        CancellationToken cancellationToken)
    {
        var account = await new AccountService(_client).CreateAsync(new AccountCreateOptions
        {
            Type = "standard",
            Country = countryCode,
            Email = email,
            BusinessProfile = new AccountBusinessProfileOptions { Name = organizationName },
        }, cancellationToken: cancellationToken);

        return account.Id;
    }

    public async Task<string> CreateOnboardingLinkAsync(
        string stripeAccountId,
        string returnUrl,
        string refreshUrl,
        CancellationToken cancellationToken)
    {
        var link = await new AccountLinkService(_client).CreateAsync(new AccountLinkCreateOptions
        {
            Account = stripeAccountId,
            Type = "account_onboarding",
            ReturnUrl = returnUrl,

            // Stripe skickar hit när länken hunnit gå ut; kliniken får då en ny.
            RefreshUrl = refreshUrl,
        }, cancellationToken: cancellationToken);

        return link.Url;
    }

    public async Task<StripeAccountStatus?> GetAccountStatusAsync(
        string stripeAccountId,
        CancellationToken cancellationToken)
    {
        try
        {
            var account = await new AccountService(_client)
                .GetAsync(stripeAccountId, cancellationToken: cancellationToken);
            return new StripeAccountStatus(
                account.ChargesEnabled,
                account.PayoutsEnabled,
                account.DetailsSubmitted);
        }
        catch (StripeException exception)
        {
            // Kan inte läsas just nu. Vi behåller den status vi redan har hellre
            // än att gissa — en felaktig "klar" skulle släppa på betalningar.
            _logger.LogWarning(exception,
                "Could not read connected account {StripeAccountId}", stripeAccountId);
            return null;
        }
    }
}

/// <summary>Används när ingen Stripe-nyckel är konfigurerad.</summary>
public sealed class NullStripeConnectService : IStripeConnectService
{
    public bool IsConfigured => false;

    public Task<string> CreateStandardAccountAsync(
        string organizationName, string? email, string countryCode, CancellationToken cancellationToken)
        => throw new InvalidOperationException("Stripe is not configured.");

    public Task<string> CreateOnboardingLinkAsync(
        string stripeAccountId, string returnUrl, string refreshUrl, CancellationToken cancellationToken)
        => throw new InvalidOperationException("Stripe is not configured.");

    public Task<StripeAccountStatus?> GetAccountStatusAsync(
        string stripeAccountId, CancellationToken cancellationToken)
        => Task.FromResult<StripeAccountStatus?>(null);
}
