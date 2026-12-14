using API_Layer.Controllers;
using API_Layer.Tenancy;
using Application_Layer.Commands.BookingCommands.ReconcilePaidBooking;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using FakeItEasy;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Test_Layer.TestDoubles;

namespace Test_Layer.BookingTests;

[TestFixture]
public sealed class StripeWebhookControllerTests
{
    [Test]
    public async Task Succeeded_event_returns_500_when_reconciliation_needs_retry()
    {
        var controller = CreateController(
            OperationResult<BookingModel>.Failure(
                "database unavailable", OperationFailureType.ExternalDependency));

        var result = await controller.Handle();

        Assert.That(result, Is.TypeOf<StatusCodeResult>());
        Assert.That(((StatusCodeResult)result).StatusCode,
            Is.EqualTo(StatusCodes.Status500InternalServerError));
    }

    [Test]
    public async Task Succeeded_event_returns_200_when_payment_is_already_reconciled()
    {
        var controller = CreateController(
            OperationResult<BookingModel>.Failure(
                "already linked", OperationFailureType.Conflict));

        var result = await controller.Handle();

        Assert.That(result, Is.TypeOf<OkResult>());
    }

    /// <summary>
    /// Webhooken bär ingen X-Booking-Location, så utan platsen i metadatan
    /// stäms betalningen av i standardsalongens scope. En kund som betalar på
    /// en filial med en omdirigeringsmetod och aldrig kommer tillbaka får då
    /// sin bokning på fel salong — och tidskontroll, behörighet och
    /// krockdetektering körs också mot fel salong.
    /// </summary>
    [Test]
    public async Task Succeeded_event_reconciles_in_the_salon_the_payment_was_made_for()
    {
        var tenantId = Guid.NewGuid();
        var organizationId = Guid.NewGuid();
        var defaultLocationId = Guid.NewGuid();
        var paidForLocationId = Guid.NewGuid();

        var stripe = A.Fake<IStripePaymentService>();
        A.CallTo(() => stripe.ParseWebhook(A<string>._, A<string>._))
            .Returns(new StripeWebhookResult(
                "payment_intent.succeeded", "pi_123", null, null,
                MerchantPaymentFakes.ConnectedAccountId, paidForLocationId));

        var merchantAccounts = A.Fake<IMerchantAccountRepository>();
        A.CallTo(() => merchantAccounts.FindByStripeAccountIdAsync(
                MerchantPaymentFakes.ConnectedAccountId))
            .Returns(new MerchantAccountModel
            {
                Id = Guid.NewGuid(),
                StripeAccountId = MerchantPaymentFakes.ConnectedAccountId,
                ChargesEnabled = true,
            });

        // Förfrågan landade i standardsalongen, eftersom webhooken saknar header.
        var scopeAccessor = A.Fake<IBusinessScopeAccessor>();
        A.CallTo(() => scopeAccessor.Current).Returns(new ResolvedBusinessScope(
            tenantId, organizationId, defaultLocationId,
            UserId: null, TenantRole: null, OrganizationRole: null, LocationRole: null));

        var scopeDirectory = A.Fake<IBusinessScopeDirectory>();
        A.CallTo(() => scopeDirectory.GetActiveLocationScopesAsync(A<CancellationToken>._))
            .Returns(new List<BusinessScopeCoordinates>
            {
                new(tenantId, organizationId, defaultLocationId),
                new(tenantId, organizationId, paidForLocationId),
            });

        // Fångar vilka koordinater avstämningen faktiskt kördes under.
        BusinessScopeCoordinates? usedScope = null;
        var scopedMediator = A.Fake<IMediator>();
        A.CallTo(() => scopedMediator.Send(A<ReconcilePaidBookingCommand>._, A<CancellationToken>._))
            .Returns(OperationResult<BookingModel>.Success(new BookingModel()));

        var executionScopes = A.Fake<IBusinessScopeExecutionScopeFactory>();
        A.CallTo(() => executionScopes.CreateScope(A<BusinessScopeCoordinates>._))
            .Invokes((BusinessScopeCoordinates coordinates) => usedScope = coordinates)
            .Returns(FakeExecutionScope(scopedMediator));

        // Mediatorn i förfrågans eget scope får aldrig användas — hade den
        // gjort det hade bokningen hamnat på standardsalongen.
        var requestMediator = A.Fake<IMediator>();

        var controller = new StripeWebhookController(
            stripe,
            requestMediator,
            NullLogger<StripeWebhookController>.Instance,
            A.Fake<IAuditActorContext>(),
            merchantAccounts,
            scopeAccessor,
            scopeDirectory,
            executionScopes);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        controller.Request.Body = new MemoryStream("{}"u8.ToArray());
        controller.Request.Headers["Stripe-Signature"] = "valid-test-signature";

        var result = await controller.Handle();

        Assert.That(result, Is.TypeOf<OkResult>());
        Assert.That(usedScope, Is.Not.Null, "avstämningen kördes inte i något platsscope alls");
        Assert.That(usedScope!.LocationId, Is.EqualTo(paidForLocationId));
        A.CallTo(() => scopedMediator.Send(
            A<ReconcilePaidBookingCommand>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => requestMediator.Send(
            A<ReconcilePaidBookingCommand>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    private static IServiceScope FakeExecutionScope(IMediator mediator)
    {
        var provider = A.Fake<IServiceProvider>();
        A.CallTo(() => provider.GetService(typeof(IMediator))).Returns(mediator);
        A.CallTo(() => provider.GetService(typeof(IAuditActorContext)))
            .Returns(A.Fake<IAuditActorContext>());

        var scope = A.Fake<IServiceScope>();
        A.CallTo(() => scope.ServiceProvider).Returns(provider);
        return scope;
    }

    private static StripeWebhookController CreateController(
        OperationResult<BookingModel> reconciliation)
    {
        var stripe = A.Fake<IStripePaymentService>();
        var mediator = A.Fake<IMediator>();
        A.CallTo(() => stripe.ParseWebhook(A<string>._, A<string>._))
            .Returns(new StripeWebhookResult(
                "payment_intent.succeeded", "pi_123", null, null,
                MerchantPaymentFakes.ConnectedAccountId));
        A.CallTo(() => mediator.Send(
                A<ReconcilePaidBookingCommand>._,
                A<CancellationToken>._))
            .Returns(reconciliation);

        // Kliniken i den här driftsättningen äger det anslutna kontot.
        var merchantAccounts = A.Fake<IMerchantAccountRepository>();
        A.CallTo(() => merchantAccounts.FindByStripeAccountIdAsync(
                MerchantPaymentFakes.ConnectedAccountId))
            .Returns(new MerchantAccountModel
            {
                Id = Guid.NewGuid(),
                StripeAccountId = MerchantPaymentFakes.ConnectedAccountId,
                ChargesEnabled = true,
            });

        // Betalningen i det här testet bär ingen plats i metadatan, så
        // avstämningen körs i det scope förfrågan redan har — precis som före
        // filialstödet. Platsvägen täcks separat.
        var scopeAccessor = A.Fake<IBusinessScopeAccessor>();
        A.CallTo(() => scopeAccessor.Current).Returns(new ResolvedBusinessScope(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            UserId: null, TenantRole: null, OrganizationRole: null, LocationRole: null));

        var controller = new StripeWebhookController(
            stripe,
            mediator,
            NullLogger<StripeWebhookController>.Instance,
            A.Fake<IAuditActorContext>(),
            merchantAccounts,
            scopeAccessor,
            A.Fake<IBusinessScopeDirectory>(),
            A.Fake<IBusinessScopeExecutionScopeFactory>());
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext(),
        };
        controller.Request.Body = new MemoryStream("{}"u8.ToArray());
        controller.Request.Headers["Stripe-Signature"] = "valid-test-signature";
        return controller;
    }
}
