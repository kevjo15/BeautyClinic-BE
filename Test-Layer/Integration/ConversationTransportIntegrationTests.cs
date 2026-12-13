using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Domain_Layer.Models;
using Infrastructure_Layer.Tenancy;
using Infrastructure_Layer.Database;
using Infrastructure_Layer.Identity;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed partial class ConversationTransportIntegrationTests
{
    private ElsaBeautyWebApplicationFactory? _factory;
    private HttpClient? _client;
    private Guid _conversationId;
    private Guid _customerId;
    private Guid _bookingId;
    private Guid _serviceId;
    private string _customerToken = string.Empty;
    private string _employeeId = string.Empty;
    private string _employeeToken = string.Empty;
    private string _outsiderId = string.Empty;
    private string _outsiderToken = string.Empty;
    private bool _hostStarted;

    /// <summary>
    /// ADR 0023: den här driftsättningens klinik, upplöst ur databasen. Den
    /// ersätter de tidigare inkompilerade GUID:erna — efter att migrationerna
    /// slagits ihop finns ingen kliniks identitet kvar i koden, så testerna
    /// måste fråga databasen precis som produktionskoden gör.
    /// </summary>
    private ClinicScope _clinic = null!;

    private sealed record ClinicScope(Guid TenantId, Guid OrganizationId, Guid LocationId);

    private static async Task<ClinicScope> ResolveClinicAsync(IServiceProvider services)
    {
        var deployment = services.GetRequiredService<DeploymentScopeOptions>();
        var database = services.GetRequiredService<ElsaBeautyDbContext>();

        return await database.Locations
            .AsNoTracking()
            .Where(location =>
                location.Tenant.Slug == deployment.TenantSlug &&
                location.Organization.Slug == deployment.OrganizationSlug &&
                location.IsDefault)
            .Select(location => new ClinicScope(
                location.TenantId,
                location.OrganizationId,
                location.Id))
            .SingleAsync();
    }

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        var baseConnectionString = Environment.GetEnvironmentVariable("ELSA_INTEGRATION_SQL");
        if (string.IsNullOrWhiteSpace(baseConnectionString))
        {
            Assert.Ignore(
                "Set ELSA_INTEGRATION_SQL to a disposable SQL Server connection to run transport integration tests.");
        }

        await ElsaBeautyWebApplicationFactory.WaitForSqlServerAsync(baseConnectionString!);

        _factory = new ElsaBeautyWebApplicationFactory(baseConnectionString!);
        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        _hostStarted = true;

        using (var clinicScope = _factory.Services.CreateScope())
        {
            _clinic = await ResolveClinicAsync(clinicScope.ServiceProvider);
        }

        await SeedScenarioAsync();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _client?.Dispose();

        if (_factory != null)
        {
            try
            {
                if (_hostStarted)
                {
                    await _factory.DeleteDatabaseAsync();
                }
            }
            finally
            {
                await _factory.DisposeAsync();
            }
        }
    }

    [Test]
    public async Task Conversation_endpoint_rejects_unauthenticated_requests()
    {
        using var response = await _client!.GetAsync($"/api/conversations/{_conversationId}/messages");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Participant_can_read_messages_while_outsider_gets_not_found()
    {
        using var participantRequest = AuthorizedRequest(
            HttpMethod.Get,
            $"/api/conversations/{_conversationId}/messages",
            _customerToken);
        using var participantResponse = await _client!.SendAsync(participantRequest);

        using var outsiderRequest = AuthorizedRequest(
            HttpMethod.Get,
            $"/api/conversations/{_conversationId}/messages",
            _outsiderToken);
        using var outsiderResponse = await _client.SendAsync(outsiderRequest);

        Assert.Multiple(() =>
        {
            Assert.That(participantResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(outsiderResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task Http_send_uses_authenticated_identity_and_server_message_metadata()
    {
        var clientMessageId = Guid.NewGuid();
        var forgedSenderId = Guid.NewGuid();
        var forgedSentAt = DateTime.UtcNow.AddYears(-5);

        using var request = AuthorizedRequest(
            HttpMethod.Post,
            $"/api/conversations/{_conversationId}/messages",
            _customerToken);
        request.Content = JsonContent.Create(new
        {
            id = clientMessageId,
            conversationId = Guid.NewGuid(),
            senderId = forgedSenderId,
            content = "Transport integration message",
            sentAt = forgedSentAt
        });

        var beforeSend = DateTime.UtcNow;
        using var response = await _client!.SendAsync(request);
        var persistedMessageId = await response.Content.ReadFromJsonAsync<Guid>();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var persistedMessage = await database.Messages.SingleAsync(message => message.Id == persistedMessageId);

        Assert.Multiple(() =>
        {
            Assert.That(persistedMessage.Id, Is.Not.EqualTo(clientMessageId));
            Assert.That(persistedMessage.SenderId, Is.EqualTo(_customerId));
            Assert.That(persistedMessage.SenderId, Is.Not.EqualTo(forgedSenderId));
            Assert.That(persistedMessage.ConversationId, Is.EqualTo(_conversationId));
            Assert.That(persistedMessage.SentAt, Is.GreaterThanOrEqualTo(beforeSend));
            Assert.That(persistedMessage.SentAt, Is.Not.EqualTo(forgedSentAt));
        });
    }

    [Test]
    public async Task Outsider_cannot_send_message_and_creates_no_row()
    {
        using var beforeScope = _factory!.Services.CreateScope();
        var beforeDatabase = beforeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var messageCountBefore = await beforeDatabase.Messages.CountAsync();

        using var request = AuthorizedRequest(
            HttpMethod.Post,
            $"/api/conversations/{_conversationId}/messages",
            _outsiderToken);
        request.Content = JsonContent.Create(new
        {
            conversationId = _conversationId,
            content = "Must not persist"
        });

        using var response = await _client!.SendAsync(request);

        using var afterScope = _factory.Services.CreateScope();
        var afterDatabase = afterScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var messageCountAfter = await afterDatabase.Messages.CountAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(messageCountAfter, Is.EqualTo(messageCountBefore));
        });
    }

    [Test]
    public async Task SignalR_requires_authentication_allows_participant_and_rejects_non_participant()
    {
        await using var unauthenticatedConnection = CreateHubConnection(accessToken: null);
        var authenticationException = Assert.CatchAsync(
            async () => await unauthenticatedConnection.StartAsync());

        Assert.That(authenticationException, Is.Not.Null);
        Assert.That(authenticationException!.ToString(), Does.Contain("401"));

        await using var participantConnection = CreateHubConnection(_customerToken);
        await participantConnection.StartAsync();
        Assert.DoesNotThrowAsync(
            async () => await participantConnection.InvokeAsync("JoinConversation", _conversationId));

        await using var outsiderConnection = CreateHubConnection(_outsiderToken);
        await outsiderConnection.StartAsync();

        var accessException = Assert.ThrowsAsync<HubException>(
            async () => await outsiderConnection.InvokeAsync("JoinConversation", _conversationId));

        Assert.That(accessException!.Message, Does.Contain("Conversation not found"));
    }

    private async Task SeedScenarioAsync()
    {
        using var scope = _factory!.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();

        var customer = await userManager.FindByEmailAsync("customer@elsabeauty.se")
            ?? throw new InvalidOperationException("The expected seeded customer was not created.");
        var employee = await userManager.FindByEmailAsync("employee@elsabeauty.se")
            ?? throw new InvalidOperationException("The expected seeded employee was not created.");

        var outsider = new ApplicationUser
        {
            UserName = "integration-outsider@elsabeauty.test",
            Email = "integration-outsider@elsabeauty.test",
            FirstName = "Integration",
            LastName = "Outsider",
            EmailConfirmed = true
        };
        var createResult = await userManager.CreateAsync(outsider, "IntegrationOnly123!");
        if (!createResult.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not create integration-test outsider: {string.Join(", ", createResult.Errors.Select(error => error.Code))}");
        }

        var roleResult = await userManager.AddToRoleAsync(outsider, "Customer");
        if (!roleResult.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not assign integration-test role: {string.Join(", ", roleResult.Errors.Select(error => error.Code))}");
        }

        _customerId = Guid.Parse(customer.Id);
        var employeeId = Guid.Parse(employee.Id);
        _employeeId = employee.Id;
        _outsiderId = outsider.Id;
        _conversationId = Guid.NewGuid();
        _bookingId = Guid.NewGuid();
        _serviceId = await database.Services.Select(service => service.Id).FirstAsync();

        // ADR 0023: kliniken är obligatorisk sedan scope-kolumnerna blev NOT NULL.
        // Testdata måste ange den lika uttryckligen som produktionskoden gör.
        var deployment = scope.ServiceProvider.GetRequiredService<DeploymentScopeOptions>();
        var clinicScope = await database.Locations
            .AsNoTracking()
            .Where(location =>
                location.Tenant.Slug == deployment.TenantSlug &&
                location.Organization.Slug == deployment.OrganizationSlug &&
                location.IsDefault)
            .Select(location => new
            {
                location.TenantId,
                location.OrganizationId,
                LocationId = location.Id
            })
            .SingleAsync();

        database.Conversations.Add(new ConversationModel
        {
            Id = _conversationId,
            TenantId = clinicScope.TenantId,
            OrganizationId = clinicScope.OrganizationId,
            ParticipantIds = [_customerId, employeeId],
            CreatedAt = DateTime.UtcNow,
            Messages =
            [
                new MessageModel
                {
                    Id = Guid.NewGuid(),
                    ConversationId = _conversationId,
                    SenderId = employeeId,
                    Content = "Existing message",
                    SentAt = DateTime.UtcNow
                }
            ]
        });
        database.Bookings.Add(new BookingModel
        {
            Id = _bookingId,
            TenantId = clinicScope.TenantId,
            OrganizationId = clinicScope.OrganizationId,
            LocationId = clinicScope.LocationId,
            UserId = customer.Id,
            EmployeeId = employee.Id,
            ServiceId = _serviceId,
            StartTime = DateTime.Now.AddDays(30),
            EndTime = DateTime.Now.AddDays(30).AddMinutes(30),
            Status = BookingStatus.Active
        });
        await database.SaveChangesAsync();

        _customerToken = await LoginAsync("customer@elsabeauty.se", "Password123!");
        _employeeToken = await LoginAsync("employee@elsabeauty.se", "Password123!");
        _outsiderToken = await LoginAsync("integration-outsider@elsabeauty.test", "IntegrationOnly123!");
    }

    private async Task<string> LoginAsync(string email, string password)
    {
        using var response = await _client!.PostAsJsonAsync("/api/auth/login", new { email, password });
        response.EnsureSuccessStatusCode();

        await using var responseStream = await response.Content.ReadAsStreamAsync();
        using var responseJson = await JsonDocument.ParseAsync(responseStream);
        return responseJson.RootElement.GetProperty("accessToken").GetString()
            ?? throw new InvalidOperationException("Login response did not contain an access token.");
    }

    private HubConnection CreateHubConnection(string? accessToken)
    {
        return new HubConnectionBuilder()
            .WithUrl("https://localhost/chatHub", options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _factory!.Server.CreateHandler();
                if (!string.IsNullOrWhiteSpace(accessToken))
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(accessToken);
                }
            })
            .Build();
    }

    private static HttpRequestMessage AuthorizedRequest(HttpMethod method, string path, string accessToken)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }
}
