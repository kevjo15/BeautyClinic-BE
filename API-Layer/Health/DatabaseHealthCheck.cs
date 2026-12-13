using Infrastructure_Layer.Database;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace API_Layer.Health;

/// <summary>
/// Readiness-kontroll: kan applikationen nå sin databas? Ingår i /ready men
/// inte i /healthz — liveness får aldrig bero på en extern resurs.
/// </summary>
public sealed class DatabaseHealthCheck : IHealthCheck
{
    private readonly ElsaBeautyDbContext _context;

    public DatabaseHealthCheck(ElsaBeautyDbContext context)
    {
        _context = context;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await _context.Database.CanConnectAsync(cancellationToken)
                ? HealthCheckResult.Healthy("Database reachable.")
                : HealthCheckResult.Unhealthy("Database not reachable.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Database check failed.", exception);
        }
    }
}
