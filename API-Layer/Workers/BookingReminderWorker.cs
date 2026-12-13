namespace API_Layer.Workers
{
    /// <summary>
    /// Periodiskt bakgrundsjobb som skickar bokningspåminnelser. Den här klassen är
    /// bara timern; koordinatorn skapar en separat Tenant/Organization/Location-scope
    /// per aktiv plats innan MediatR och business repositories används.
    ///
    /// Config (sektion "Reminders"): Enabled (default true), LeadTimeHours (default 24),
    /// PollIntervalMinutes (default 5).
    /// </summary>
    public class BookingReminderWorker : BackgroundService
    {
        private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);

        private readonly BookingReminderRunCoordinator _coordinator;
        private readonly IConfiguration _configuration;
        private readonly ILogger<BookingReminderWorker> _logger;

        public BookingReminderWorker(
            BookingReminderRunCoordinator coordinator,
            IConfiguration configuration,
            ILogger<BookingReminderWorker> logger)
        {
            _coordinator = coordinator;
            _configuration = configuration;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_configuration.GetValue("Reminders:Enabled", true))
            {
                _logger.LogInformation("Booking reminders are disabled (Reminders:Enabled=false)");
                return;
            }

            var leadTimeHours = _configuration.GetValue("Reminders:LeadTimeHours", 24);
            var pollInterval = TimeSpan.FromMinutes(_configuration.GetValue("Reminders:PollIntervalMinutes", 5));

            _logger.LogInformation(
                "Booking reminder worker started (lead time {LeadTimeHours}h, poll interval {PollInterval})",
                leadTimeHours, pollInterval);

            try
            {
                // Låt migrering/seedning bli klar innan första körningen.
                await Task.Delay(StartupDelay, stoppingToken);

                using var timer = new PeriodicTimer(pollInterval);
                do
                {
                    try
                    {
                        await _coordinator.RunAsync(leadTimeHours, stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // Loopen får aldrig dö — nästa tick försöker igen.
                        _logger.LogError(ex, "Booking reminder run failed");
                    }
                } while (await timer.WaitForNextTickAsync(stoppingToken));
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown.
            }
        }
    }
}
