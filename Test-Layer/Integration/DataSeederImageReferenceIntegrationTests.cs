using Domain_Layer.Models;
using Infrastructure_Layer.Database;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Seeder = Infrastructure_Layer.DataSeeder.DataSeeder;

namespace Test_Layer.Integration;

[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class DataSeederImageReferenceIntegrationTests
{
    // Historical seed fixtures, not addresses discovered from a deployed clinic.
    private static readonly IReadOnlyDictionary<Guid, string> HistoricalSeedImages = new Dictionary<Guid, string>
    {
        [Guid.Parse("78BD2011-7143-4344-A909-03D533B1E99E")] = "images/services/c51afadc-460c-4901-8292-1f98c58cb355.png",
        [Guid.Parse("9C3A162A-C74C-42E1-A8F7-42E2A7379720")] = "images/services/91581ea5-8ce9-4f00-8dc1-20f88eac78ae.png",
        [Guid.Parse("8FFA1DB5-0965-4EC2-8C89-4459C9ACFDB1")] = "images/services/5565f6e4-51d3-4a78-9954-88d60bfaa585.png",
        [Guid.Parse("067FD02F-7BCE-4ECD-8C18-C0E8045FDD42")] = "images/services/2524f7e4-cceb-41cd-88bc-0a3d2c222d29.png",
        [Guid.Parse("BE9909FB-D2BF-4A90-B5A8-D8259489ED5F")] = "images/services/e6e0f306-3093-477b-9e0b-21be10b6c5b8.png",
        [Guid.Parse("E606735E-4248-4898-9FF5-DE847C9FA8CB")] = "images/services/c39355a4-2709-4484-b2fe-1857cd6543ab.png",
        [Guid.Parse("D08C2D95-9199-4C97-94DF-F38B144241EB")] = "images/services/4d405cc9-319a-43a4-a4c4-d4f52ff6a8f3.png"
    };

    private ElsaBeautyWebApplicationFactory? _factory;
    private HttpClient? _client;
    private bool _hostStarted;

    [OneTimeSetUp]
    public async Task StartDisposableDatabase()
    {
        var connection = Environment.GetEnvironmentVariable("ELSA_INTEGRATION_SQL");
        if (string.IsNullOrWhiteSpace(connection))
        {
            Assert.Ignore("Set ELSA_INTEGRATION_SQL to run isolated SQL seeder integration tests.");
        }

        await ElsaBeautyWebApplicationFactory.WaitForSqlServerAsync(connection!);
        _factory = new ElsaBeautyWebApplicationFactory(connection!);
        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        _hostStarted = true;
    }

    [OneTimeTearDown]
    public async Task DeleteDisposableDatabase()
    {
        _client?.Dispose();
        if (_factory is null)
        {
            return;
        }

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

    [TestCase("public-azure")]
    [TestCase("public-cdn-query")]
    [TestCase("remote-historical-path")]
    [TestCase("relative-blob")]
    [TestCase("namespaced-blob")]
    [TestCase("empty")]
    [TestCase("malformed")]
    [TestCase("localhost")]
    [TestCase("wrong-port")]
    [TestCase("https-local")]
    [TestCase("wrong-account")]
    [TestCase("host-suffix")]
    [TestCase("userinfo")]
    [TestCase("fragment")]
    [TestCase("custom-local-object")]
    [TestCase("another-seed-object")]
    [TestCase("dot-segment-alias")]
    public async Task Repeated_seed_preserves_unrecognized_or_customized_references_verbatim(string scenario)
    {
        var expected = HistoricalSeedImages.ToDictionary(
            image => image.Key,
            image => ReferenceFor(scenario, image.Key, image.Value));
        await SetSeedReferencesAsync(expected);

        await RunSeederAsync();
        await RunSeederAsync();

        Assert.That(await ReadSeedReferencesAsync(), Is.EquivalentTo(expected));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Repeated_seed_normalizes_only_matching_historical_local_seed_images(bool withQuery)
    {
        await SetSeedReferencesAsync(HistoricalSeedImages.ToDictionary(
            image => image.Key,
            image => $"http://127.0.0.1:10000/devstoreaccount1/{image.Value}" +
                     (withQuery ? "?sv=synthetic-test-version&sig=synthetic-test-signature" : string.Empty)));

        await RunSeederAsync();
        await RunSeederAsync();

        Assert.That(await ReadSeedReferencesAsync(), Is.EquivalentTo(HistoricalSeedImages));
    }

    [Test]
    public async Task Seed_preserves_unknown_service_even_when_its_reference_matches_a_historical_seed_image()
    {
        var id = Guid.NewGuid();
        var expected = $"http://127.0.0.1:10000/devstoreaccount1/{HistoricalSeedImages.First().Value}";
        using (var scope = _factory!.Services.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            var owner = await database.Services.AsNoTracking().FirstAsync();
            database.Services.Add(new ServiceModel
            {
                Id = id,
                TenantId = owner.TenantId,
                OrganizationId = owner.OrganizationId,
                Name = "Synthetic customized treatment",
                Duration = TimeSpan.FromMinutes(30),
                ImageUrl = expected
            });
            await database.SaveChangesAsync();
        }

        await RunSeederAsync();
        await RunSeederAsync();

        using var readScope = _factory!.Services.CreateScope();
        var persisted = await readScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>()
            .Services.AsNoTracking().SingleAsync(service => service.Id == id);
        Assert.That(persisted.ImageUrl, Is.EqualTo(expected));
    }

    private async Task SetSeedReferencesAsync(IReadOnlyDictionary<Guid, string> references)
    {
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var ids = references.Keys.ToArray();
        var services = await database.Services.Where(service => ids.Contains(service.Id)).ToListAsync();
        Assert.That(services, Has.Count.EqualTo(7), "The real startup seeder must create all historical treatments.");
        foreach (var service in services)
        {
            service.ImageUrl = references[service.Id];
        }
        await database.SaveChangesAsync();
    }

    private async Task RunSeederAsync()
    {
        using var scope = _factory!.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<Seeder>().SeedAsync();
    }

    private async Task<Dictionary<Guid, string>> ReadSeedReferencesAsync()
    {
        using var scope = _factory!.Services.CreateScope();
        var ids = HistoricalSeedImages.Keys.ToArray();
        return await scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>().Services
            .AsNoTracking()
            .Where(service => ids.Contains(service.Id))
            .ToDictionaryAsync(service => service.Id, service => service.ImageUrl);
    }

    private static string ReferenceFor(string scenario, Guid id, string blobPath) => scenario switch
    {
        "public-azure" => $"https://syntheticaccount.blob.core.windows.net/images/custom/{id}.png",
        "public-cdn-query" => $"http://marketing.example.test/photos/{id}.png?version=custom&crop=portrait",
        "remote-historical-path" => $"https://marketing.example.test/devstoreaccount1/{blobPath}?version=custom",
        "relative-blob" => blobPath,
        "namespaced-blob" => $"images/tenants/synthetic/organizations/synthetic/services/{id}.png",
        "empty" => string.Empty,
        "malformed" => $"http://[invalid/{id}.png",
        "localhost" => $"http://localhost:10000/devstoreaccount1/{blobPath}",
        "wrong-port" => $"http://127.0.0.1:10001/devstoreaccount1/{blobPath}",
        "https-local" => $"https://127.0.0.1:10000/devstoreaccount1/{blobPath}",
        "wrong-account" => $"http://127.0.0.1:10000/customaccount/{blobPath}",
        "host-suffix" => $"http://127.0.0.1.example.test:10000/devstoreaccount1/{blobPath}",
        "userinfo" => $"http://custom@127.0.0.1:10000/devstoreaccount1/{blobPath}",
        "fragment" => $"http://127.0.0.1:10000/devstoreaccount1/{blobPath}#custom",
        "custom-local-object" => $"http://127.0.0.1:10000/devstoreaccount1/images/custom/{id}.png?version=custom",
        "another-seed-object" => $"http://127.0.0.1:10000/devstoreaccount1/{HistoricalSeedImages.First(image => image.Key != id).Value}",
        "dot-segment-alias" => $"http://127.0.0.1:10000/devstoreaccount1/custom/../{blobPath}",
        _ => throw new ArgumentOutOfRangeException(nameof(scenario))
    };
}
