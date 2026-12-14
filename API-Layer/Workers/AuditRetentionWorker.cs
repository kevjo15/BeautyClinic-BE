using Application_Layer.Commands.AuditCommands.PurgeExpiredAuditEvents;
using MediatR;

namespace API_Layer.Workers;

/// <summary>
/// Gallrar utgångna auditrader en gång per dygn.
///
/// Kör utan klinikscope, till skillnad från de andra jobben: gallringen arbetar
/// över hela tabellen inklusive plattformens egna rader, och en per-klinik-loop
/// skulle missa dem.
///
/// Config (sektion "AuditRetention"): Enabled (default true),
/// IntervalHours (default 24), MaxRowsPerRun (default 5000).
/// </summary>
public sealed class AuditRetentionWorker : BackgroundService
{
    // Sent nog att starten inte konkurrerar med migrering och provisionering.
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AuditRetentionWorker> _logger;

    public AuditRetentionWorker(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<AuditRetentionWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_configuration.GetValue("AuditRetention:Enabled", true))
        {
            _logger.LogInformation(
                "Audit retention is disabled (AuditRetention:Enabled=false)");
            return;
        }

        var interval = TimeSpan.FromHours(
            _configuration.GetValue("AuditRetention:IntervalHours", 24));
        var maxRows = _configuration.GetValue("AuditRetention:MaxRowsPerRun", 5000);

        _logger.LogInformation(
            "Audit retention worker started (interval {Interval}, max {MaxRows} rows per run)",
            interval, maxRows);

        try
        {
            await Task.Delay(StartupDelay, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(maxRows, stoppingToken);
                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal avstängning.
        }
    }

    private async Task RunOnceAsync(int maxRows, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            var result = await mediator.Send(
                new PurgeExpiredAuditEventsCommand(maxRows), cancellationToken);

            if (result.Successful && result.Data > 0)
            {
                _logger.LogInformation(
                    "Audit retention removed {Count} expired row(s).", result.Data);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Ett misslyckat varv får inte döda jobbet. Rader som skulle gallrats
            // ligger kvar till nästa dygn, vilket är ofarligt.
            _logger.LogError(exception, "Audit retention run failed.");
        }
    }
}
