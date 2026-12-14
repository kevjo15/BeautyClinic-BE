using Application_Layer.Commands.NotificationCommands.DispatchNotificationOutbox;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using API_Layer.Tenancy;
using MediatR;

namespace API_Layer.Workers;

/// <summary>
/// Gör om utskick som misslyckats. Klassen är bara timern; körningen sker med
/// en egen Tenant/Organization/Location-scope per aktiv plats, precis som
/// påminnelserna — repositories är fail-closed utan scope.
///
/// Config (sektion "NotificationOutbox"): Enabled (default true),
/// PollIntervalMinutes (default 1), BatchSize (default 25).
/// </summary>
public sealed class NotificationOutboxWorker : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);

    private readonly IServiceScopeFactory _platformScopeFactory;
    private readonly IBusinessScopeExecutionScopeFactory _executionScopeFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<NotificationOutboxWorker> _logger;

    public NotificationOutboxWorker(
        IServiceScopeFactory platformScopeFactory,
        IBusinessScopeExecutionScopeFactory executionScopeFactory,
        IConfiguration configuration,
        ILogger<NotificationOutboxWorker> logger)
    {
        _platformScopeFactory = platformScopeFactory;
        _executionScopeFactory = executionScopeFactory;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_configuration.GetValue("NotificationOutbox:Enabled", true))
        {
            _logger.LogInformation(
                "Notification outbox is disabled (NotificationOutbox:Enabled=false)");
            return;
        }

        var pollInterval = TimeSpan.FromMinutes(
            _configuration.GetValue("NotificationOutbox:PollIntervalMinutes", 1));
        var batchSize = _configuration.GetValue("NotificationOutbox:BatchSize", 25);

        _logger.LogInformation(
            "Notification outbox worker started (poll interval {PollInterval}, batch {BatchSize})",
            pollInterval, batchSize);

        try
        {
            await Task.Delay(StartupDelay, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(batchSize, stoppingToken);
                await Task.Delay(pollInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal avstängning.
        }
    }

    private async Task RunOnceAsync(int batchSize, CancellationToken cancellationToken)
    {
        IReadOnlyList<BusinessScopeCoordinates> businessScopes;

        try
        {
            using var platformScope = _platformScopeFactory.CreateScope();
            var directory = platformScope.ServiceProvider
                .GetRequiredService<IBusinessScopeDirectory>();
            businessScopes = await directory.GetActiveLocationScopesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Ett misslyckat varv får inte döda arbetaren — nästa varv försöker igen.
            _logger.LogError(exception, "Could not read active locations for the outbox run.");
            return;
        }

        foreach (var coordinates in businessScopes)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                using var executionScope = _executionScopeFactory.CreateScope(coordinates);
                var mediator = executionScope.ServiceProvider.GetRequiredService<IMediator>();
                var result = await mediator.Send(
                    new DispatchNotificationOutboxCommand(batchSize), cancellationToken);

                if (result.Successful && result.Data > 0)
                {
                    _logger.LogInformation(
                        "Outbox delivered {Count} message(s) for location {LocationId}.",
                        result.Data, coordinates.LocationId);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(exception,
                    "Outbox run failed for location {LocationId}.", coordinates.LocationId);
            }
        }
    }
}
