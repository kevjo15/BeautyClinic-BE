using API_Layer.Tenancy;
using Application_Layer.Commands.BookingCommands.SendDueBookingReminders;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using MediatR;

namespace API_Layer.Workers;

public sealed class BookingReminderRunCoordinator
{
    private readonly IServiceScopeFactory _platformScopeFactory;
    private readonly IBusinessScopeExecutionScopeFactory _executionScopeFactory;
    private readonly ILogger<BookingReminderRunCoordinator> _logger;

    public BookingReminderRunCoordinator(
        IServiceScopeFactory platformScopeFactory,
        IBusinessScopeExecutionScopeFactory executionScopeFactory,
        ILogger<BookingReminderRunCoordinator> logger)
    {
        _platformScopeFactory = platformScopeFactory;
        _executionScopeFactory = executionScopeFactory;
        _logger = logger;
    }

    public async Task<int> RunAsync(int leadTimeHours, CancellationToken cancellationToken)
    {
        IReadOnlyList<BusinessScopeCoordinates> businessScopes;
        using (var platformScope = _platformScopeFactory.CreateScope())
        {
            var directory = platformScope.ServiceProvider
                .GetRequiredService<IBusinessScopeDirectory>();
            businessScopes = await directory.GetActiveLocationScopesAsync(cancellationToken);
        }

        var totalSent = 0;
        foreach (var coordinates in businessScopes)
        {
            try
            {
                using var executionScope = _executionScopeFactory.CreateScope(coordinates);
                var mediator = executionScope.ServiceProvider.GetRequiredService<IMediator>();
                var result = await mediator.Send(
                    new SendDueBookingRemindersCommand(leadTimeHours),
                    cancellationToken);

                if (result.Successful)
                {
                    totalSent += result.Data;
                }
                else
                {
                    _logger.LogWarning(
                        "Booking reminder run failed for tenant {TenantId}, organization {OrganizationId}, location {LocationId}: {Error}",
                        coordinates.TenantId,
                        coordinates.OrganizationId,
                        coordinates.LocationId,
                        result.Error);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Booking reminder execution failed for tenant {TenantId}, organization {OrganizationId}, location {LocationId}",
                    coordinates.TenantId,
                    coordinates.OrganizationId,
                    coordinates.LocationId);
            }
        }

        return totalSent;
    }
}
