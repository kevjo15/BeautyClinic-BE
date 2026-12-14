using Infrastructure_Layer.Identity;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

public sealed partial class ConversationTransportIntegrationTests
{
    [TestCase("chatHub")]
    [TestCase("notificationHub")]
    public async Task SignalR_closes_an_open_websocket_when_its_access_token_expires(string hub)
    {
        var settings = new ConfigurationBuilder()
            .AddConfiguration(_factory!.Services.GetRequiredService<IConfiguration>())
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["JwtSettings:ExpiryMinutes"] = TimeSpan.FromSeconds(6).TotalMinutes.ToString()
            })
            .Build();
        var earliestExpiry = DateTime.UtcNow.AddSeconds(5);
        var token = await new JwtTokenGenerator(settings).GenerateToken(_employeeId, null, ["Employee"]);
        var closed = new TaskCompletionSource<DateTime>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var connection = new HubConnectionBuilder()
            .WithUrl($"https://localhost/{hub}", options =>
            {
                options.Transports = HttpTransportType.WebSockets;
                options.SkipNegotiation = true;
                options.WebSocketFactory = async (context, cancellationToken) =>
                {
                    var client = _factory.Server.CreateWebSocketClient();
                    var uri = new UriBuilder(context.Uri) { Query = $"access_token={token}" };
                    return await client.ConnectAsync(uri.Uri, cancellationToken);
                };
            })
            .Build();
        connection.Closed += _ =>
        {
            closed.TrySetResult(DateTime.UtcNow);
            return Task.CompletedTask;
        };

        await connection.StartAsync();
        Assert.That(connection.State, Is.EqualTo(HubConnectionState.Connected));
        var closedAt = await closed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.That(closedAt, Is.GreaterThanOrEqualTo(earliestExpiry), "Connection dropped before token expiration.");
        Assert.That(connection.State, Is.EqualTo(HubConnectionState.Disconnected));
    }
}
