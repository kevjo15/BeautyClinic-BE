using Application_Layer.Commands.BookingCommands.MarkBookingNoShow;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using FakeItEasy;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Test_Layer.TestDoubles;

namespace Test_Layer.BookingTests;

/// <summary>
/// ADR 0005: kliniken är betalningsmottagare på sitt eget anslutna Stripe-konto.
/// Utan ett aktivt konto får ingen betalning ske — pengar får aldrig hamna på
/// plattformens konto, vilket är hela poängen med den valda modellen.
/// </summary>
public sealed class MerchantAccountPaymentTests
{
    [Test]
    public async Task Payments_are_refused_until_stripe_says_the_clinic_can_take_charges()
    {
        var cases = new (string Name, MerchantAccountModel? Account)[]
        {
            ("inget konto alls", null),
            ("konto skapat men inte klart hos Stripe", new MerchantAccountModel
            {
                StripeAccountId = "acct_1", ChargesEnabled = false, DetailsSubmitted = true,
            }),
            ("konto avstängt av oss", new MerchantAccountModel
            {
                StripeAccountId = "acct_2", ChargesEnabled = true, DisabledAtUtc = DateTime.UtcNow,
            }),
        };

        foreach (var (name, account) in cases)
        {
            var result = await ResolveAsync(account, stripeConfigured: true);

            Assert.Multiple(() =>
            {
                Assert.That(result.Successful, Is.False, name);
                Assert.That(result.Error, Is.EqualTo(MerchantPaymentContext.UnavailableMessage), name);
            });
        }
    }

    [Test]
    public async Task An_active_account_is_the_only_thing_that_unlocks_payment()
    {
        var active = new MerchantAccountModel
        {
            StripeAccountId = "acct_live",
            ChargesEnabled = true,
            PayoutsEnabled = true,
            DetailsSubmitted = true,
        };

        var enabled = await ResolveAsync(active, stripeConfigured: true);
        var withoutStripeKeys = await ResolveAsync(active, stripeConfigured: false);

        Assert.Multiple(() =>
        {
            Assert.That(enabled.Successful, Is.True, enabled.Error);
            Assert.That(enabled.Data, Is.EqualTo("acct_live"));

            // Utan konfigurerade Stripe-nycklar spelar kontots status ingen roll.
            Assert.That(withoutStripeKeys.Successful, Is.False);
        });
    }

    [Test]
    public async Task No_show_fee_is_charged_on_the_clinics_account_with_a_prefixed_key()
    {
        var booking = new BookingModel
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            OrganizationId = Guid.NewGuid(),
            LocationId = Guid.NewGuid(),
            UserId = "customer-1",
            ServiceId = Guid.NewGuid(),
            StartTime = SwedishTime.Now.AddHours(-2),
            EndTime = SwedishTime.Now.AddHours(-1),
            Status = BookingStatus.Active,
            StripePaymentMethodId = "pm_saved",
        };

        var stripe = A.Fake<IStripePaymentService>();
        A.CallTo(() => stripe.IsConfigured).Returns(true);
        A.CallTo(() => stripe.ChargeOffSessionAsync(
                A<string>._, A<string>._, A<string>._, A<long>._, A<string>._, A<string>._,
                A<IDictionary<string, string>>._, A<string>._, A<CancellationToken>._))
            .Returns(new StripeChargeResult(true, "pi_fee", "succeeded", null));
        A.CallTo(() => stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_fee", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 20000, false, new Dictionary<string, string>()));

        var bookings = A.Fake<IBookingRepository>();
        A.CallTo(() => bookings.GetByIdAsync(booking.Id)).Returns(booking);

        var paymentCustomers = A.Fake<IPaymentCustomerRepository>();
        A.CallTo(() => paymentCustomers.GetForUserAsync("customer-1"))
            .Returns(new PaymentCustomerModel
            {
                UserId = "customer-1",
                StripeCustomerId = "cus_at_this_clinic",
            });

        var handler = new MarkBookingNoShowCommandHandler(
            bookings,
            A.Fake<IUserRepository>(),
            A.Fake<IServiceRepository>(),
            stripe,
            A.Fake<IMediator>(),
            A.Fake<INotificationService>(), A.Fake<INotificationOutboxRepository>(),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(),
            NullLogger<MarkBookingNoShowCommandHandler>.Instance,
            A.Fake<IBookingAuthorizationService>(),
            A.Fake<IAuditEventWriter>(),
            MerchantPaymentFakes.Connected(),
            paymentCustomers, A.Fake<INotificationRepository>(), Test_Layer.TestDoubles.BookingReviewFakes.MutationLock(), Test_Layer.TestDoubles.ApplicationTransactionFakes.Create());

        var result = await handler.Handle(
            new MarkBookingNoShowCommand(booking.Id), CancellationToken.None);

        Assert.That(result.Successful, Is.True, result.Error);

        // Kontot, klinikens egen customer och den prefixade nyckeln — alla tre
        // måste följa med, annars kan avgiften dras från fel konto eller
        // dubbeldebiteras vid ett omförsök.
        A.CallTo(() => stripe.ChargeOffSessionAsync(
                MerchantPaymentFakes.ConnectedAccountId,
                "cus_at_this_clinic",
                "pm_saved",
                A<long>._, A<string>._, A<string>._,
                A<IDictionary<string, string>>._,
                $"{MerchantPaymentFakes.ConnectedAccountId}:noshow-{booking.Id}",
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task A_customer_without_a_saved_card_at_this_clinic_is_not_charged()
    {
        var booking = new BookingModel
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            OrganizationId = Guid.NewGuid(),
            LocationId = Guid.NewGuid(),
            UserId = "customer-1",
            ServiceId = Guid.NewGuid(),
            StartTime = SwedishTime.Now.AddHours(-2),
            EndTime = SwedishTime.Now.AddHours(-1),
            Status = BookingStatus.Active,
            StripePaymentMethodId = "pm_saved",
        };

        var stripe = A.Fake<IStripePaymentService>();
        A.CallTo(() => stripe.IsConfigured).Returns(true);
        var bookings = A.Fake<IBookingRepository>();
        A.CallTo(() => bookings.GetByIdAsync(booking.Id)).Returns(booking);

        // Personen har kort hos en annan klinik, men inte hos den här.
        var paymentCustomers = A.Fake<IPaymentCustomerRepository>();
        A.CallTo(() => paymentCustomers.GetForUserAsync(A<string>._))
            .Returns((PaymentCustomerModel?)null);

        var handler = new MarkBookingNoShowCommandHandler(
            bookings, A.Fake<IUserRepository>(), A.Fake<IServiceRepository>(), stripe,
            A.Fake<IMediator>(), A.Fake<INotificationService>(), A.Fake<INotificationOutboxRepository>(),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(),
            NullLogger<MarkBookingNoShowCommandHandler>.Instance,
            A.Fake<IBookingAuthorizationService>(), A.Fake<IAuditEventWriter>(),
            MerchantPaymentFakes.Connected(), paymentCustomers, A.Fake<INotificationRepository>(), Test_Layer.TestDoubles.BookingReviewFakes.MutationLock(), Test_Layer.TestDoubles.ApplicationTransactionFakes.Create());

        var result = await handler.Handle(
            new MarkBookingNoShowCommand(booking.Id), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(booking.Status, Is.EqualTo(BookingStatus.Active));
        });
        A.CallTo(() => stripe.ChargeOffSessionAsync(
                A<string>._, A<string>._, A<string>._, A<long>._, A<string>._, A<string>._,
                A<IDictionary<string, string>>._, A<string>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task The_same_person_gets_one_stripe_customer_per_clinic()
    {
        var stripe = A.Fake<IStripePaymentService>();
        A.CallTo(() => stripe.EnsureCustomerAsync(
                A<string>._, A<string>._, A<string>._, A<string>._, A<string>._, A<CancellationToken>._))
            .Returns("cus_new");

        PaymentCustomerModel? stored = null;
        var repository = A.Fake<IPaymentCustomerRepository>();
        A.CallTo(() => repository.GetForUserAsync("user-1")).ReturnsLazily(() => stored);
        A.CallTo(() => repository.AddAsync(A<PaymentCustomerModel>._))
            .Invokes((PaymentCustomerModel customer) => stored = customer);

        var provider = new PaymentCustomerProvider(repository, stripe);
        var user = new UserModel { Id = "user-1", Email = "kund@exempel.test" };

        var first = await provider.EnsureAsync("acct_a", user, CancellationToken.None);
        var second = await provider.EnsureAsync("acct_a", user, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo("cus_new"));
            Assert.That(second, Is.EqualTo("cus_new"), "Andra bokningen ska återanvända kunden.");
        });

        // Kunden skapas hos Stripe exakt en gång per klinik.
        A.CallTo(() => stripe.EnsureCustomerAsync(
                "acct_a", "user-1", A<string>._, A<string>._, A<string>._, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    private static Task<OperationResult<string>> ResolveAsync(
        MerchantAccountModel? account,
        bool stripeConfigured)
    {
        var merchantAccounts = A.Fake<IMerchantAccountRepository>();
        A.CallTo(() => merchantAccounts.GetForCurrentOrganizationAsync()).Returns(account);

        var stripe = A.Fake<IStripePaymentService>();
        A.CallTo(() => stripe.IsConfigured).Returns(stripeConfigured);

        return new MerchantPaymentContext(merchantAccounts, stripe).RequireConnectedAccountAsync();
    }
}
