using API_Layer.Tenancy;
using Application_Layer.Commands.BookingCommands.ReconcileNoShowFee;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using FakeItEasy;
using Infrastructure_Layer.Tenancy;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Test_Layer.TestDoubles;

namespace Test_Layer.TenancyTests;

[TestFixture]
public class BookingRequestDispatcherTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task Trusted_location_dispatch_preserves_integration_actor_without_transferring_membership(bool integration)
    {
        var services = new ServiceCollection();
        services.AddScoped<BusinessScopeAccessor>();
        services.AddScoped<IBusinessScopeAccessor>(sp => sp.GetRequiredService<BusinessScopeAccessor>());
        services.AddScoped<IBusinessScopeInitializer>(sp => sp.GetRequiredService<BusinessScopeAccessor>());
        services.AddScoped<IAuditActorContext, AuditActorContext>();
        services.AddScoped<IBookingRepository>(_ => A.Fake<IBookingRepository>());
        AuditActor? observedActor = null; ResolvedBusinessScope? observedScope = null;
        services.AddScoped<IMediator>(sp =>
        {
            var mediator = A.Fake<IMediator>();
            A.CallTo(() => mediator.Send(A<ReconcileNoShowFeeCommand>._, A<CancellationToken>._))
                .Invokes(() =>
                {
                    observedActor = sp.GetRequiredService<IAuditActorContext>().OverrideActor;
                    observedScope = sp.GetRequiredService<IBusinessScopeAccessor>().Current;
                }).Returns(OperationResult<BookingModel>.Success(new BookingModel()));
            return mediator;
        });
        services.AddScoped<BookingRequestDispatcher>();
        using var provider = services.BuildServiceProvider();
        using var root = provider.CreateScope();
        var current = BookingReviewFakes.Scope with { UserId = "staff", LocationRole = LocationMembershipRole.Employee };
        root.ServiceProvider.GetRequiredService<IBusinessScopeInitializer>().Initialize(current);
        if (integration) root.ServiceProvider.GetRequiredService<IAuditActorContext>().UseIntegrationActor(AuditIntegrations.StripeWebhook);
        var location = Guid.NewGuid();
        var dispatcher = root.ServiceProvider.GetRequiredService<BookingRequestDispatcher>();
        await dispatcher.SendAsync(new ReconcileNoShowFeeCommand("pi_fee"),
            new BusinessScopeCoordinates(current.TenantId, current.OrganizationId, location));

        Assert.That(observedActor, Is.EqualTo(integration ? AuditActor.ForIntegration(AuditIntegrations.StripeWebhook) : null));
        Assert.That(observedScope!.LocationId, Is.EqualTo(location));
        Assert.That(observedScope.UserId, Is.EqualTo(current.UserId));
        Assert.That(observedScope.LocationRole, Is.Null);
    }
}
