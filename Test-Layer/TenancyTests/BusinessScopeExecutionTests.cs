using API_Layer.Tenancy;
using API_Layer.Workers;
using Application_Layer.Commands.BookingCommands.SendDueBookingReminders;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using FakeItEasy;
using Infrastructure_Layer.Tenancy;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Test_Layer.TenancyTests;

[TestFixture]
public class BusinessScopeExecutionTests
{
    [Test]
    public void ExecutionScopeFactory_InitializesExactSystemScopeBeforeUse()
    {
        var services = new ServiceCollection();
        services.AddScoped<BusinessScopeAccessor>();
        services.AddScoped<IBusinessScopeAccessor>(provider =>
            provider.GetRequiredService<BusinessScopeAccessor>());
        services.AddScoped<IBusinessScopeInitializer>(provider =>
            provider.GetRequiredService<BusinessScopeAccessor>());
        using var provider = services.BuildServiceProvider();
        var factory = new BusinessScopeExecutionScopeFactory(
            provider.GetRequiredService<IServiceScopeFactory>());
        var coordinates = new BusinessScopeCoordinates(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        using var executionScope = factory.CreateScope(coordinates);
        var resolved = executionScope.ServiceProvider
            .GetRequiredService<IBusinessScopeAccessor>()
            .Current;

        Assert.Multiple(() =>
        {
            Assert.That(resolved.TenantId, Is.EqualTo(coordinates.TenantId));
            Assert.That(resolved.OrganizationId, Is.EqualTo(coordinates.OrganizationId));
            Assert.That(resolved.LocationId, Is.EqualTo(coordinates.LocationId));
            Assert.That(resolved.UserId, Is.Null);
            Assert.That(resolved.HasStaffMembership, Is.False);
        });
    }

    [Test]
    public async Task ReminderCoordinator_ContinuesWithNextScopeWhenOneScopeFails()
    {
        var first = new BusinessScopeCoordinates(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var second = new BusinessScopeCoordinates(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var directory = A.Fake<IBusinessScopeDirectory>();
        A.CallTo(() => directory.GetActiveLocationScopesAsync(A<CancellationToken>._))
            .Returns(new[] { first, second });

        var platformProvider = A.Fake<IServiceProvider>();
        var platformScope = A.Fake<IServiceScope>();
        var platformScopeFactory = A.Fake<IServiceScopeFactory>();
        A.CallTo(() => platformScope.ServiceProvider).Returns(platformProvider);
        A.CallTo(() => platformProvider.GetService(typeof(IBusinessScopeDirectory)))
            .Returns(directory);
        A.CallTo(() => platformScopeFactory.CreateScope()).Returns(platformScope);

        var failingMediator = A.Fake<IMediator>();
        A.CallTo(() => failingMediator.Send(
                A<SendDueBookingRemindersCommand>._,
                A<CancellationToken>._))
            .Throws(new InvalidOperationException("scope failed"));
        var healthyMediator = A.Fake<IMediator>();
        A.CallTo(() => healthyMediator.Send(
                A<SendDueBookingRemindersCommand>._,
                A<CancellationToken>._))
            .Returns(OperationResult<int>.Success(2));

        var failingProvider = A.Fake<IServiceProvider>();
        var healthyProvider = A.Fake<IServiceProvider>();
        A.CallTo(() => failingProvider.GetService(typeof(IMediator))).Returns(failingMediator);
        A.CallTo(() => healthyProvider.GetService(typeof(IMediator))).Returns(healthyMediator);
        var failingScope = A.Fake<IServiceScope>();
        var healthyScope = A.Fake<IServiceScope>();
        A.CallTo(() => failingScope.ServiceProvider).Returns(failingProvider);
        A.CallTo(() => healthyScope.ServiceProvider).Returns(healthyProvider);

        var executionFactory = A.Fake<IBusinessScopeExecutionScopeFactory>();
        A.CallTo(() => executionFactory.CreateScope(first)).Returns(failingScope);
        A.CallTo(() => executionFactory.CreateScope(second)).Returns(healthyScope);
        var coordinator = new BookingReminderRunCoordinator(
            platformScopeFactory,
            executionFactory,
            NullLogger<BookingReminderRunCoordinator>.Instance);

        var sent = await coordinator.RunAsync(24, CancellationToken.None);

        Assert.That(sent, Is.EqualTo(2));
        A.CallTo(() => executionFactory.CreateScope(first)).MustHaveHappenedOnceExactly();
        A.CallTo(() => executionFactory.CreateScope(second)).MustHaveHappenedOnceExactly();
        A.CallTo(() => healthyMediator.Send(
                A<SendDueBookingRemindersCommand>.That.Matches(command =>
                    command.LeadTimeHours == 24),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }
}
