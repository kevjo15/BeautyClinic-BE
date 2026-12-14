using System.Net;

namespace Test_Layer.Integration;

public sealed partial class ConversationTransportIntegrationTests
{
    [Test]
    public async Task Health_endpoints_answer_anonymously_through_the_real_pipeline()
    {
        // Ingen Authorization-header: proberna har inga credentials, så endpointsen
        // måste vara explicit anonyma trots den fail-closed fallback-policyn, och
        // de får inte stoppas av BusinessScopeMiddleware.
        using var liveResponse = await _client!.GetAsync("/healthz");
        var liveBody = await liveResponse.Content.ReadAsStringAsync();

        using var readyResponse = await _client.GetAsync("/ready");
        var readyBody = await readyResponse.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(liveResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(liveBody, Is.EqualTo("Healthy"));
            Assert.That(readyResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK),
                "readiness ska vara Healthy när fixture-databasen är nåbar");
            Assert.That(readyBody, Is.EqualTo("Healthy"));
        });
    }
}
