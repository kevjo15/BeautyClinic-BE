using API_Layer.Middleware;
using Application_Layer.Interfaces;
using Infrastructure_Layer.Database;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Test_Layer.Integration;

internal sealed class ElsaBeautyWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _databaseConnectionString;

    /// <summary>
    /// Gästkoden och hanteringstoken finns bara i mejlet. Testerna behöver samma
    /// väg som kunden, så utskicket fångas i stället för att exponeras i ett API-svar.
    /// </summary>
    public CapturingGuestBookingEmailService GuestEmails { get; } = new();

    /// <summary>
    /// ADR 0005: Stripe anropas aldrig från testerna. Den här står i stället och
    /// låter oss driva hela kedjan — koppling, granskning, godkännande — utan
    /// att skapa något i ett riktigt Stripe-konto.
    /// </summary>
    public FakeStripeConnectService StripeConnect { get; } = new();

    public ElsaBeautyWebApplicationFactory(string baseConnectionString)
    {
        var connectionBuilder = new SqlConnectionStringBuilder(baseConnectionString)
        {
            InitialCatalog = $"ElsaBeautyIntegration_{Guid.NewGuid():N}",
            Pooling = false,
            TrustServerCertificate = true
        };

        _databaseConnectionString = connectionBuilder.ConnectionString;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("IntegrationTests");
        builder.UseSetting("ConnectionStrings:DefaultConnection", _databaseConnectionString);
        builder.UseSetting(
            "JwtSettings:Secret",
            "IntegrationTestsOnlySecretKeyWithAtLeastThirtyTwoCharacters!");
        builder.UseSetting("JwtSettings:Issuer", "ElsaBeautyIntegrationTests");
        builder.UseSetting("JwtSettings:Audience", "ElsaBeautyIntegrationTests");
        builder.UseSetting("JwtSettings:ExpiryMinutes", "15");
        builder.UseSetting("JwtSettings:RefreshTokenExpiryDays", "7");
        builder.UseSetting(
            "JwtSettings:RefreshTokenPepper",
            "IntegrationTestsOnlyRefreshTokenPepper!");
        builder.UseSetting(
            "GuestBooking:SecretPepper",
            "IntegrationTestsOnlyGuestBookingPepper!");
        // TestServer har ingen verklig socket, så varje anrop hamnar i samma
        // partition. Utan generösa gränser skulle sviten strypa sig själv och
        // resultatet spegla testordningen i stället för koden.
        builder.UseSetting($"RateLimiting:{RateLimitingExtensions.LoginPolicy}:PermitLimit", "1000");
        builder.UseSetting($"RateLimiting:{RateLimitingExtensions.PasswordResetPolicy}:PermitLimit", "1000");
        builder.UseSetting($"RateLimiting:{RateLimitingExtensions.GuestVerificationPolicy}:PermitLimit", "1000");
        builder.UseSetting($"RateLimiting:{RateLimitingExtensions.GuestBookingPolicy}:PermitLimit", "1000");
        // ADR 0023: kliniken finns inte längre i någon migration, så testvärden
        // måste konfigurera den lika fullständigt som en riktig driftsättning.
        // Utan visningsnamnen skulle provisioneringen falla tillbaka på slug:en.
        builder.UseSetting("Deployment:TenantSlug", "elsa-beauty");
        builder.UseSetting("Deployment:OrganizationSlug", "elsa-beauty");
        builder.UseSetting("Deployment:TenantName", "Elsa Beauty");
        builder.UseSetting("Deployment:OrganizationName", "Elsa Beauty");
        builder.UseSetting("Deployment:FirstLocationName", "Huvudsalong");
        builder.UseSetting("Deployment:FirstLocationTimeZoneId", "Europe/Stockholm");
        builder.UseSetting("Reminders:Enabled", "false");
        // Kön drivs uttryckligen i testerna; en timer i bakgrunden skulle göra
        // resultatet beroende av när den råkade vakna.
        builder.UseSetting("NotificationOutbox:Enabled", "false");
        // Gallringen drivs uttryckligen i testerna av samma skäl.
        builder.UseSetting("AuditRetention:Enabled", "false");
        builder.UseSetting("Storage:ConnectionString", string.Empty);
        builder.UseSetting("CommunicationServices:ConnectionString", string.Empty);
        builder.UseSetting("Stripe:SecretKey", string.Empty);

        builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IGuestBookingEmailService>(GuestEmails));
            services.Replace(ServiceDescriptor.Singleton<IStripeConnectService>(StripeConnect));
        });
    }

    public async Task DeleteDatabaseAsync()
    {
        using var scope = Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        await database.Database.EnsureDeletedAsync();
    }

    public static async Task WaitForSqlServerAsync(
        string baseConnectionString,
        CancellationToken cancellationToken = default)
    {
        var connectionBuilder = new SqlConnectionStringBuilder(baseConnectionString)
        {
            InitialCatalog = "master",
            ConnectTimeout = 2,
            Pooling = false,
            TrustServerCertificate = true
        };

        var deadline = DateTime.UtcNow.AddSeconds(90);
        Exception? lastException = null;

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                await using var connection = new SqlConnection(connectionBuilder.ConnectionString);
                await connection.OpenAsync(cancellationToken);
                return;
            }
            catch (Exception exception) when (
                exception is SqlException or InvalidOperationException &&
                !cancellationToken.IsCancellationRequested)
            {
                lastException = exception;
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
        }

        throw new InvalidOperationException(
            "SQL Server did not become available for the integration-test fixture.",
            lastException);
    }
}

internal sealed class CapturingGuestBookingEmailService : IGuestBookingEmailService
{
    private readonly object _gate = new();

    public string? LastCode { get; private set; }
    public string? LastCodeRecipient { get; private set; }
    public string? LastManagementToken { get; private set; }
    public int ConfirmationCount { get; private set; }

    public Task SendVerificationCodeAsync(
        string email,
        string firstName,
        string code,
        TimeSpan validFor,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            LastCode = code;
            LastCodeRecipient = email;
        }

        return Task.CompletedTask;
    }

    public Task SendBookingConfirmationAsync(
        GuestBookingConfirmationEmail confirmation,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            LastManagementToken = confirmation.ManagementToken;
            ConfirmationCount++;
        }

        return Task.CompletedTask;
    }

    /// <summary>Omskickade länkar fångas separat från den ursprungliga bekräftelsen.</summary>
    public IReadOnlyList<GuestManagementLink> LastResentLinks { get; private set; } = [];
    public string? LastResendRecipient { get; private set; }
    public int ResendCount { get; private set; }

    public Task SendManagementLinksAsync(
        GuestManagementLinksEmail links,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            LastResentLinks = links.Links;
            LastResendRecipient = links.Email;
            ResendCount++;
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// Beter sig som Stripe utan att vara Stripe: skapar konto-id, ger en
/// registreringslänk och svarar med den bedömning testet ställt in.
/// </summary>
internal sealed class FakeStripeConnectService : IStripeConnectService
{
    private int _createdAccounts;

    public bool IsConfigured => true;
    public int CreatedAccountCount => _createdAccounts;
    public int OnboardingLinkCount { get; private set; }
    public string? LastReturnUrl { get; private set; }

    /// <summary>Stripes svar. Null betyder att kontot inte kan läsas.</summary>
    public StripeAccountStatus? Status { get; set; } =
        new(ChargesEnabled: false, PayoutsEnabled: false, DetailsSubmitted: false);

    public Task<string> CreateStandardAccountAsync(
        string organizationName, string? email, string countryCode, CancellationToken cancellationToken)
        => Task.FromResult($"acct_fake_{Interlocked.Increment(ref _createdAccounts)}");

    public Task<string> CreateOnboardingLinkAsync(
        string stripeAccountId, string returnUrl, string refreshUrl, CancellationToken cancellationToken)
    {
        OnboardingLinkCount++;
        LastReturnUrl = returnUrl;
        return Task.FromResult($"https://connect.stripe.test/setup/{stripeAccountId}");
    }

    public Task<StripeAccountStatus?> GetAccountStatusAsync(
        string stripeAccountId, CancellationToken cancellationToken)
        => Task.FromResult(Status);
}
