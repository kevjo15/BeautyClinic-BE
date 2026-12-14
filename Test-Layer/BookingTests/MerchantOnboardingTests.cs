using Application_Layer.Commands.OrganizationAdministration.ConnectMerchantAccount;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Application_Layer.Queries.OrganizationAdministration.GetMerchantAccountStatus;
using Domain_Layer.Models.SaaS;
using FakeItEasy;
using Microsoft.Extensions.Configuration;

namespace Test_Layer.BookingTests;

/// <summary>
/// ADR 0005: kliniken kopplar sitt eget Stripe-konto. Vi tar aldrig emot bank-
/// eller ägaruppgifter, och bara Stripes egen bedömning släpper på betalning.
/// </summary>
public sealed class MerchantOnboardingTests
{
    [Test]
    public async Task Connecting_creates_one_account_and_reuses_it_if_the_clinic_starts_over()
    {
        var context = new OnboardingTestContext();

        var first = await context.ConnectAsync();
        var second = await context.ConnectAsync();

        Assert.Multiple(() =>
        {
            Assert.That(first.Successful, Is.True, first.Error);
            Assert.That(first.Data!.OnboardingUrl, Is.EqualTo("https://connect.stripe.test/setup"));
            Assert.That(second.Successful, Is.True, second.Error);
        });

        // Ett avbrutet försök får inte lämna kliniken med två konton.
        A.CallTo(() => context.Connect.CreateStandardAccountAsync(
                A<string>._, A<string>._, A<string>._, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();

        // Men en ny registreringslänk hämtas varje gång — de är kortlivade.
        A.CallTo(() => context.Connect.CreateOnboardingLinkAsync(
                "acct_created", A<string>._, A<string>._, A<CancellationToken>._))
            .MustHaveHappenedTwiceExactly();
    }

    [Test]
    public async Task A_new_account_cannot_take_payments_until_stripe_says_so()
    {
        var context = new OnboardingTestContext();
        await context.ConnectAsync();

        var beforeReview = await context.StatusAsync();

        // Kliniken har lämnat sina uppgifter men Stripe granskar ännu.
        context.StripeSays(new StripeAccountStatus(
            ChargesEnabled: false, PayoutsEnabled: false, DetailsSubmitted: true));
        var awaiting = await context.RefreshAsync();

        // Stripe godkänner.
        context.StripeSays(new StripeAccountStatus(
            ChargesEnabled: true, PayoutsEnabled: true, DetailsSubmitted: true));
        var approved = await context.RefreshAsync();

        Assert.Multiple(() =>
        {
            Assert.That(beforeReview.Data!.IsConnected, Is.True);
            Assert.That(beforeReview.Data.CanAcceptPayments, Is.False);

            Assert.That(awaiting.Data!.AwaitingStripeReview, Is.True);
            Assert.That(awaiting.Data.CanAcceptPayments, Is.False);

            Assert.That(approved.Data!.CanAcceptPayments, Is.True);
            Assert.That(approved.Data.AwaitingStripeReview, Is.False);
            Assert.That(approved.Data.DashboardUrl,
                Is.EqualTo(MerchantAccountProjection.StripeDashboardUrl));
        });
    }

    [Test]
    public async Task An_unreadable_stripe_account_keeps_the_status_we_already_had()
    {
        var context = new OnboardingTestContext();
        await context.ConnectAsync();
        context.StripeSays(new StripeAccountStatus(true, true, true));
        await context.RefreshAsync();

        // Stripe svarar inte. Att gissa "klar" vore att släppa på betalningar
        // utan täckning; att gissa "inte klar" vore att stänga av en fungerande klinik.
        context.StripeSays(null);
        var afterOutage = await context.RefreshAsync();

        Assert.That(afterOutage.Data!.CanAcceptPayments, Is.True);
    }

    [Test]
    public async Task Only_a_real_change_is_written_and_audited()
    {
        var context = new OnboardingTestContext();
        await context.ConnectAsync();
        context.StripeSays(new StripeAccountStatus(true, true, true));

        await context.RefreshAsync();
        await context.RefreshAsync();

        // Andra läsningen ger samma svar och ska varken spara eller auditera.
        A.CallTo(() => context.MerchantAccounts.UpdateAsync(A<MerchantAccountModel>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => context.Audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.MerchantAccountStatusChanged)))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Every_operation_requires_organization_administration()
    {
        var context = new OnboardingTestContext();
        A.CallTo(() => context.Authorization.EnsureCanManageOrganization())
            .Throws(new BusinessAccessDeniedException("nope"));

        Assert.Multiple(() =>
        {
            Assert.ThrowsAsync<BusinessAccessDeniedException>(() => context.ConnectAsync());
            Assert.ThrowsAsync<BusinessAccessDeniedException>(() => context.RefreshAsync());
            Assert.ThrowsAsync<BusinessAccessDeniedException>(() => context.StatusAsync());
        });

        A.CallTo(() => context.Connect.CreateStandardAccountAsync(
                A<string>._, A<string>._, A<string>._, A<CancellationToken>._))
            .MustNotHaveHappened();
        await Task.CompletedTask;
    }

    [Test]
    public async Task Audit_records_stripes_verdict_and_never_bank_details()
    {
        var context = new OnboardingTestContext();
        await context.ConnectAsync();
        context.StripeSays(new StripeAccountStatus(true, false, true));

        await context.RefreshAsync();

        A.CallTo(() => context.Audit.StageMandatory(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.MerchantAccountStatusChanged &&
                    draft.Metadata != null &&
                    draft.Metadata.Contains("chargesEnabled") &&
                    !draft.Metadata.Contains("acct_") &&
                    !draft.Metadata.Contains("iban") &&
                    !draft.Metadata.Contains("Klinik"))))
            .MustHaveHappenedOnceExactly();
    }
}

internal sealed class OnboardingTestContext
{
    private MerchantAccountModel? _stored;
    private StripeAccountStatus? _stripeStatus;

    public OnboardingTestContext()
    {
        Authorization = A.Fake<IOrganizationAdministrationAuthorizationService>();
        Organizations = A.Fake<IOrganizationAdministrationRepository>();
        MerchantAccounts = A.Fake<IMerchantAccountRepository>();
        Connect = A.Fake<IStripeConnectService>();
        Audit = A.Fake<IAuditEventWriter>();

        A.CallTo(() => Connect.IsConfigured).Returns(true);
        A.CallTo(() => Organizations.GetOrganizationAsync(A<CancellationToken>._))
            .Returns(new OrganizationModel
            {
                Id = Guid.NewGuid(),
                Name = "Klinik Testsson",
                ContactEmail = "kontakt@klinik.test",
            });
        A.CallTo(() => Connect.CreateStandardAccountAsync(
                A<string>._, A<string>._, A<string>._, A<CancellationToken>._))
            .Returns("acct_created");
        A.CallTo(() => Connect.CreateOnboardingLinkAsync(
                A<string>._, A<string>._, A<string>._, A<CancellationToken>._))
            .Returns("https://connect.stripe.test/setup");
        A.CallTo(() => Connect.GetAccountStatusAsync(A<string>._, A<CancellationToken>._))
            .ReturnsLazily(() => _stripeStatus);

        A.CallTo(() => MerchantAccounts.GetForCurrentOrganizationAsync())
            .ReturnsLazily(() => _stored);
        A.CallTo(() => MerchantAccounts.AddAsync(A<MerchantAccountModel>._))
            .Invokes((MerchantAccountModel account) => _stored = account);
    }

    public IOrganizationAdministrationAuthorizationService Authorization { get; }
    public IOrganizationAdministrationRepository Organizations { get; }
    public IMerchantAccountRepository MerchantAccounts { get; }
    public IStripeConnectService Connect { get; }
    public IAuditEventWriter Audit { get; }

    public void StripeSays(StripeAccountStatus? status) => _stripeStatus = status;

    public Task<Domain_Layer.Common.OperationResult<Application_Layer.DTOs.MerchantOnboardingLinkDTO>>
        ConnectAsync() =>
        new ConnectMerchantAccountCommandHandler(
            Authorization, Organizations, MerchantAccounts, Connect, Audit, Configuration())
            .Handle(new ConnectMerchantAccountCommand(), CancellationToken.None);

    public Task<Domain_Layer.Common.OperationResult<Application_Layer.DTOs.MerchantAccountStatusDTO>>
        RefreshAsync() =>
        new RefreshMerchantAccountCommandHandler(Authorization, MerchantAccounts, Connect, Audit)
            .Handle(new RefreshMerchantAccountCommand(), CancellationToken.None);

    public Task<Domain_Layer.Common.OperationResult<Application_Layer.DTOs.MerchantAccountStatusDTO>>
        StatusAsync() =>
        new GetMerchantAccountStatusQueryHandler(Authorization, MerchantAccounts)
            .Handle(new GetMerchantAccountStatusQuery(), CancellationToken.None);

    private static IConfiguration Configuration() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Notifications:AppBaseUrl"] = "https://klinik.test",
        }).Build();
}
