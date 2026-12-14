using System.Net;
using System.Net.Http.Json;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

/// <summary>
/// ADR 0005 genom hela stacken: bara en organisationsadministratör kopplar
/// klinikens Stripe-konto, betalningar är stängda tills Stripe säger ja, och
/// auditspåret bär aldrig något Stripe äger.
/// </summary>
public sealed partial class ConversationTransportIntegrationTests
{
    private const string PaymentsUrl = "/api/admin/organization/payments";

    [Test]
    public async Task Clinic_payments_stay_closed_until_stripe_enables_the_connected_account()
    {
        var client = _client!;
        var adminToken = await GenerateAccessTokenAsync("admin@elsabeauty.se");
        _factory!.StripeConnect.Status = new StripeAccountStatus(false, false, false);

        // 1. Ingen får röra betalningarna utan att vara organisationsadministratör.
        using var anonymousResponse = await client.GetAsync(PaymentsUrl);
        using var customerRequest = AuthorizedRequest(HttpMethod.Get, PaymentsUrl, _customerToken);
        using var customerResponse = await client.SendAsync(customerRequest);

        // 2. Före koppling: inget konto, ingen betalning.
        using var beforeRequest = AuthorizedRequest(HttpMethod.Get, PaymentsUrl, adminToken);
        using var beforeResponse = await client.SendAsync(beforeRequest);
        var before = await beforeResponse.Content.ReadFromJsonAsync<MerchantAccountStatusDTO>();

        using var setupIntentRequest = AuthorizedRequest(
            HttpMethod.Post, "/api/payments/setup-intent", _customerToken);
        using var setupIntentResponse = await client.SendAsync(setupIntentRequest);
        var setupIntentBody = await setupIntentResponse.Content.ReadAsStringAsync();

        // 3. Kopplingen startas, och ett avbrutet försök återupptas.
        using var connectRequest = AuthorizedRequest(
            HttpMethod.Post, $"{PaymentsUrl}/connect", adminToken);
        using var connectResponse = await client.SendAsync(connectRequest);
        var connect = await connectResponse.Content.ReadFromJsonAsync<MerchantOnboardingLinkDTO>();

        using var resumeRequest = AuthorizedRequest(
            HttpMethod.Post, $"{PaymentsUrl}/connect", adminToken);
        using var resumeResponse = await client.SendAsync(resumeRequest);

        // 4. Uppgifterna är inlämnade men Stripe granskar ännu.
        _factory.StripeConnect.Status = new StripeAccountStatus(false, false, true);
        using var reviewRequest = AuthorizedRequest(
            HttpMethod.Post, $"{PaymentsUrl}/refresh", adminToken);
        using var reviewResponse = await client.SendAsync(reviewRequest);
        var underReview = await reviewResponse.Content.ReadFromJsonAsync<MerchantAccountStatusDTO>();

        // 5. Stripe godkänner.
        _factory.StripeConnect.Status = new StripeAccountStatus(true, true, true);
        using var approveRequest = AuthorizedRequest(
            HttpMethod.Post, $"{PaymentsUrl}/refresh", adminToken);
        using var approveResponse = await client.SendAsync(approveRequest);
        var approved = await approveResponse.Content.ReadFromJsonAsync<MerchantAccountStatusDTO>();

        // 6. Stripe slutar svara — den status vi har ska stå kvar.
        _factory.StripeConnect.Status = null;
        using var outageRequest = AuthorizedRequest(
            HttpMethod.Post, $"{PaymentsUrl}/refresh", adminToken);
        using var outageResponse = await client.SendAsync(outageRequest);
        var afterOutage = await outageResponse.Content.ReadFromJsonAsync<MerchantAccountStatusDTO>();

        using var verificationScope = _factory.Services.CreateScope();
        var verification = verificationScope.ServiceProvider
            .GetRequiredService<ElsaBeautyDbContext>();
        var merchantAccounts = await verification.MerchantAccounts.AsNoTracking().ToListAsync();
        var merchantAudit = await verification.AuditEvents
            .AsNoTracking()
            .Where(row => row.TargetType == AuditTargetTypes.MerchantAccount)
            .ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(anonymousResponse.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(customerResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

            Assert.That(before!.IsConnected, Is.False);
            Assert.That(before.CanAcceptPayments, Is.False);

            // Utan kopplat konto får ingen betalning påbörjas.
            Assert.That(setupIntentResponse.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(setupIntentBody, Does.Contain(MerchantPaymentContext.UnavailableMessage));

            Assert.That(connectResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(connect!.OnboardingUrl, Does.StartWith("https://connect.stripe.test/setup/"));
            Assert.That(resumeResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));

            // Ett avbrutet försök ger en ny länk men aldrig ett andra konto.
            Assert.That(_factory.StripeConnect.CreatedAccountCount, Is.EqualTo(1));
            Assert.That(_factory.StripeConnect.OnboardingLinkCount, Is.EqualTo(2));
            Assert.That(merchantAccounts, Has.Count.EqualTo(1));

            // Stripe skickar tillbaka till klinikens betalningssida.
            Assert.That(_factory.StripeConnect.LastReturnUrl, Does.Contain("/admin/betalningar"));

            Assert.That(underReview!.AwaitingStripeReview, Is.True);
            Assert.That(underReview.CanAcceptPayments, Is.False);

            Assert.That(approved!.CanAcceptPayments, Is.True);
            Assert.That(approved.PayoutsEnabled, Is.True);
            Assert.That(approved.DashboardUrl,
                Is.EqualTo(MerchantAccountProjection.StripeDashboardUrl));

            // Ett Stripe-avbrott får varken slå av eller på betalningar.
            Assert.That(afterOutage!.CanAcceptPayments, Is.True);

            // Kontot ägs av den här driftsättningens organisation.
            Assert.That(merchantAccounts[0].TenantId,
                Is.EqualTo(_clinic.TenantId));
            Assert.That(merchantAccounts[0].OrganizationId,
                Is.EqualTo(_clinic.OrganizationId));

            // Auditen bär Stripes verdikt — aldrig konto-id eller bankuppgifter.
            Assert.That(merchantAudit, Is.Not.Empty);
            foreach (var row in merchantAudit)
            {
                Assert.That(row.Metadata ?? string.Empty, Does.Not.Contain("acct_"));
                Assert.That(row.Metadata ?? string.Empty, Does.Not.Contain("iban"));
                Assert.That(row.TargetId, Does.Not.Contain("acct_"));
            }
        });
    }
}
