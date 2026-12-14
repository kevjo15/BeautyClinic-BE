using System.Net;
using API_Layer.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.UserTests;

/// <summary>
/// En delad global gräns gör ett inloggningsskydd till en självförvållad
/// överbelastning: den som gissar lösenord låser ute alla andra användare.
/// Varje policy måste därför ha en egen budget per anropare.
/// </summary>
public sealed class RateLimitPartitioningTests
{
    private const string CallerHeader = "X-Test-Caller";

    [TestCase(RateLimitingExtensions.LoginPolicy, 5)]
    [TestCase(RateLimitingExtensions.PasswordResetPolicy, 3)]
    [TestCase(RateLimitingExtensions.GuestVerificationPolicy, 5)]
    [TestCase(RateLimitingExtensions.GuestBookingPolicy, 20)]
    public async Task One_caller_hitting_the_limit_does_not_lock_out_everyone_else(
        string policyName,
        int permitLimit)
    {
        await using var app = await StartProbeAsync(policyName);
        using var client = app.GetTestClient();

        // Förbruka hela budgeten för den första anroparen.
        for (var attempt = 1; attempt <= permitLimit; attempt++)
        {
            using var allowed = await SendAsync(client, "203.0.113.10");
            Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK),
                $"{policyName}: anrop {attempt} inom budgeten nekades.");
        }

        using var throttled = await SendAsync(client, "203.0.113.10");
        using var otherCaller = await SendAsync(client, "203.0.113.11");

        Assert.Multiple(() =>
        {
            Assert.That(throttled.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests),
                $"{policyName}: budgeten begränsar inte den som överskrider den.");
            Assert.That(otherCaller.StatusCode, Is.EqualTo(HttpStatusCode.OK),
                $"{policyName}: en annan anropare stängdes ute av någon annans trafik.");
        });
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string caller)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/probe");
        request.Headers.Add(CallerHeader, caller);
        return client.SendAsync(request);
    }

    /// <summary>
    /// Minimal värd med den riktiga policyregistreringen. Anroparens adress
    /// sätts från en header eftersom TestServer inte har någon verklig socket.
    /// </summary>
    private static async Task<WebApplication> StartProbeAsync(string policyName)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddRateLimiting();

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Connection.RemoteIpAddress =
                IPAddress.Parse(context.Request.Headers[CallerHeader].ToString());
            await next();
        });
        app.UseRateLimiter();
        app.MapGet("/probe", () => Results.Ok()).RequireRateLimiting(policyName);

        await app.StartAsync();
        return app;
    }
}
