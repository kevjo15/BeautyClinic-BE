using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;

namespace API_Layer.Middleware;

public static class RateLimitingExtensions
{
    public const string LoginPolicy = "login";
    public const string PasswordResetPolicy = "password-reset";
    public const string GuestVerificationPolicy = "guest-verification";
    public const string GuestBookingPolicy = "guest-booking";

    /// <summary>
    /// Gränserna är driftinställningar, inte konstanter: en testvärd eller en
    /// belastad produktionsmiljö ska kunna justera dem utan kodändring.
    /// Standardvärdena nedan gäller när inget är konfigurerat.
    /// </summary>
    public static IServiceCollection AddRateLimiting(
        this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        services.AddRateLimiter(options =>
        {
            // Varje gräns partitioneras per anropare. En delad global gräns hade
            // låtit en enda anropare stänga ute samtliga användare på plattformen
            // — tänkt skydd mot lösenordsgissning, men i praktiken en
            // överbelastning av den egna tjänsten.
            options.AddPolicy(LoginPolicy, PartitionedByCaller(
                configuration, LoginPolicy, defaultPermitLimit: 5));

            // Stramare för lösenordsåterställning — varje anrop kan trigga ett mejl.
            options.AddPolicy(PasswordResetPolicy, PartitionedByCaller(
                configuration, PasswordResetPolicy, defaultPermitLimit: 3));

            options.AddPolicy(GuestVerificationPolicy, PartitionedByCaller(
                configuration, GuestVerificationPolicy, defaultPermitLimit: 5));
            options.AddPolicy(GuestBookingPolicy, PartitionedByCaller(
                configuration, GuestBookingPolicy, defaultPermitLimit: 20));

            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        });

        return services;
    }

    private static Func<HttpContext, RateLimitPartition<string>> PartitionedByCaller(
        IConfiguration? configuration,
        string policyName,
        int defaultPermitLimit)
    {
        var permitLimit = configuration?.GetValue<int?>($"RateLimiting:{policyName}:PermitLimit")
            ?? defaultPermitLimit;
        var windowSeconds = configuration?.GetValue<int?>($"RateLimiting:{policyName}:WindowSeconds")
            ?? 60;

        return context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromSeconds(windowSeconds),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            });
    }
}
