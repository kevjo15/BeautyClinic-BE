using System.Net;
using System.Text.Json;
using Application_Layer.Common;
using Application_Layer.DTOs;
using FakeItEasy;
using Infrastructure_Layer.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Stripe;

namespace Test_Layer.BookingTests;

[TestFixture]
public class StripeNoShowChargeAdapterTests
{
    private const string Account = "acct_fee_review";
    private const string Customer = "cus_fee_review";
    private const string Method = "pm_fee_review";
    private readonly Guid _bookingId = Guid.Parse("874706d0-9a42-42a3-b43b-21a4d055391b");
    private readonly Dictionary<string, string> _metadata = new()
    {
        ["purpose"] = NoShowFeePayment.Purpose, ["bookingId"] = "874706d0-9a42-42a3-b43b-21a4d055391b",
        ["tenantId"] = "tenant", ["organizationId"] = "organization", ["locationId"] = "location"
    };
    private List<StripeRequest> _requests = null!;
    private Queue<StripeResponse> _responses = null!;
    private StripePaymentService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _requests = []; _responses = new();
        var http = A.Fake<Stripe.IHttpClient>();
        A.CallTo(() => http.MakeRequestAsync(A<StripeRequest>._, A<CancellationToken>._))
            .ReturnsLazily((StripeRequest request, CancellationToken _) =>
            {
                _requests.Add(request);
                Assert.That(_responses, Is.Not.Empty, "Unexpected provider request: " + request.Method);
                return Task.FromResult(_responses.Dequeue());
            });
        _service = new StripePaymentService(new StripeClient("sk_test_review_only", httpClient: http),
            null, NullLogger<StripePaymentService>.Instance, ["pi_legacy_platform"]);
    }

    [Test]
    public async Task A_known_legacy_platform_payment_never_reaches_a_connected_account()
    {
        var info = await _service.GetPaymentIntentAsync(Account, "pi_legacy_platform", CancellationToken.None);
        var refund = await _service.RefundAsync(Account, "pi_legacy_platform", null, "refund-test", CancellationToken.None);

        Assert.That(info, Is.Null);
        Assert.That(refund.Succeeded, Is.False);
        Assert.That(refund.Error, Does.Contain("Kontakta salongen"));
        Assert.That(_requests, Is.Empty);
    }

    [Test]
    public async Task A_paid_intent_older_than_the_request_key_on_a_later_page_is_reused()
    {
        _responses.Enqueue(Page(true, Intent("pi_other", Guid.NewGuid())));
        _responses.Enqueue(Page(false, Intent("pi_original", _bookingId)));
        var result = await Charge();
        Assert.That(result.Succeeded, Is.True);
        Assert.That(result.PaymentIntentId, Is.EqualTo("pi_original"));
        Assert.That(_requests, Has.Count.EqualTo(2));
        Assert.That(_requests[1].Uri.Query, Does.Contain("starting_after=pi_other"));
        AssertScopedReads(); AssertNoCreate();
    }

    [Test]
    public async Task The_exact_legacy_booking_id_only_fee_is_also_reused()
    {
        var intent = Intent("pi_legacy", _bookingId);
        intent["metadata"] = new Dictionary<string, string> { ["bookingId"] = _bookingId.ToString() };
        _responses.Enqueue(Page(false, intent));
        Assert.That((await Charge()).PaymentIntentId, Is.EqualTo("pi_legacy"));
        AssertNoCreate();
    }

    [TestCase("amount")]
    [TestCase("currency")]
    [TestCase("payment_method")]
    [TestCase("scope")]
    [TestCase("processing")]
    [TestCase("requires_action")]
    [TestCase("refunded")]
    [TestCase("partial_refund")]
    public async Task An_incompatible_or_uncertain_prior_intent_blocks_new_money_movement(string change)
    {
        var intent = Intent("pi_original", _bookingId);
        switch (change)
        {
            case "amount": intent["amount"] = 10000; break;
            case "currency": intent["currency"] = "eur"; break;
            case "payment_method": intent["payment_method"] = "pm_old"; break;
            case "scope": ((Dictionary<string, string>)intent["metadata"])["organizationId"] = "foreign"; break;
            case "processing": case "requires_action": intent["status"] = change; break;
            case "refunded": intent["latest_charge"] = new { id = "ch_fee", @object = "charge", refunded = true, amount_refunded = 20000 }; break;
            case "partial_refund": intent["latest_charge"] = new { id = "ch_fee", @object = "charge", refunded = false, amount_refunded = 5000 }; break;
        }
        _responses.Enqueue(Page(false, intent));
        var result = await Charge();
        Assert.That(result.Succeeded, Is.False); AssertNoCreate();
    }

    [Test]
    public async Task A_second_matching_intent_on_a_later_page_is_not_hidden_by_the_first_match()
    {
        _responses.Enqueue(Page(true, Intent("pi_first", _bookingId)));
        _responses.Enqueue(Page(false, Intent("pi_second", _bookingId)));
        Assert.That((await Charge()).Succeeded, Is.False);
        Assert.That(_requests, Has.Count.EqualTo(2)); AssertNoCreate();
    }

    [Test]
    public async Task Unknown_metadata_for_the_same_booking_blocks_creation()
    {
        var intent = Intent("pi_unknown", _bookingId);
        intent["metadata"] = new Dictionary<string, string> { ["bookingId"] = _bookingId.ToString(), ["purpose"] = "unknown" };
        _responses.Enqueue(Page(false, intent));
        Assert.That((await Charge()).Succeeded, Is.False); AssertNoCreate();
    }

    [Test]
    public async Task A_bounded_but_incomplete_history_fails_closed()
    {
        for (var page = 0; page < 20; page++)
            _responses.Enqueue(Page(true, Intent("pi_other_" + page, Guid.NewGuid())));
        Assert.That((await Charge()).Succeeded, Is.False);
        Assert.That(_requests, Has.Count.EqualTo(20)); AssertNoCreate();
    }

    [Test]
    public async Task An_empty_page_claiming_more_results_is_not_permission_to_charge()
    {
        _responses.Enqueue(Page(true));
        Assert.That((await Charge()).Succeeded, Is.False); AssertNoCreate();
    }

    [Test]
    public async Task A_history_provider_error_is_not_permission_to_charge()
    {
        _responses.Enqueue(Response(new { error = new { type = "api_error", message = "temporary" } }, HttpStatusCode.ServiceUnavailable));
        Assert.That((await Charge()).Succeeded, Is.False); AssertNoCreate();
    }

    [Test]
    public async Task The_provider_projection_preserves_a_partial_refund_amount()
    {
        var intent = Intent("pi_partial", _bookingId);
        intent["latest_charge"] = new { id = "ch_fee", @object = "charge", refunded = false, amount_refunded = 5000 };
        _responses.Enqueue(Response(intent));
        var info = await _service.GetPaymentIntentAsync(Account, "pi_partial", CancellationToken.None);
        Assert.That(info!.Refunded, Is.True);
        Assert.That(info.AmountRefundedMinorUnit, Is.EqualTo(5000));
        Assert.That(_requests.Single().StripeHeaders["Stripe-Account"], Is.EqualTo(Account));
    }

    [Test]
    public async Task Only_a_complete_history_without_a_match_can_create_using_the_original_scoped_key()
    {
        _responses.Enqueue(Page(false, Intent("pi_other", Guid.NewGuid())));
        _responses.Enqueue(Response(Intent("pi_new", _bookingId)));
        var result = await Charge();
        Assert.That(result.Succeeded, Is.True); Assert.That(result.PaymentIntentId, Is.EqualTo("pi_new"));
        Assert.That(_requests.Select(r => r.Method), Is.EqualTo(new[] { HttpMethod.Get, HttpMethod.Post }));
        AssertScopedReads();
        Assert.That(_requests[1].StripeHeaders["Stripe-Account"], Is.EqualTo(Account));
        Assert.That(_requests[1].StripeHeaders["Idempotency-Key"], Is.EqualTo(Account + ":noshow-" + _bookingId));
        using var content = _requests[1].Content;
        var body = await content.ReadAsStringAsync();
        Assert.That(body, Does.Contain("customer=" + Customer));
        Assert.That(body, Does.Contain("payment_method=" + Method));
    }

    private Task<StripeChargeResult> Charge() => _service.ChargeOffSessionAsync(Account, Customer, Method,
        20000, "sek", "No-show review", _metadata, Account + ":noshow-" + _bookingId, CancellationToken.None);

    private void AssertNoCreate() => Assert.That(_requests.All(r => r.Method == HttpMethod.Get), Is.True);
    private void AssertScopedReads()
    {
        foreach (var request in _requests.Where(r => r.Method == HttpMethod.Get))
        {
            Assert.That(request.StripeHeaders["Stripe-Account"], Is.EqualTo(Account));
            Assert.That(request.Uri.Query, Does.Contain("customer=" + Customer));
            Assert.That(request.Uri.Query, Does.Not.Contain("created"), "Old charges cannot be excluded by a time cutoff.");
        }
    }

    private Dictionary<string, object> Intent(string id, Guid bookingId) => new()
    {
        ["id"] = id, ["object"] = "payment_intent", ["status"] = "succeeded", ["amount"] = 20000,
        ["amount_received"] = 20000, ["currency"] = "sek", ["customer"] = Customer,
        ["payment_method"] = Method, ["created"] = 1704067200,
        ["metadata"] = new Dictionary<string, string>(_metadata) { ["bookingId"] = bookingId.ToString() }
    };
    private static StripeResponse Page(bool more, params Dictionary<string, object>[] intents) =>
        Response(new { @object = "list", data = intents, has_more = more, url = "/v1/payment_intents" });
    private static StripeResponse Response(object body, HttpStatusCode status = HttpStatusCode.OK)
    {
        using var response = new HttpResponseMessage(status);
        return new StripeResponse(status, response.Headers, JsonSerializer.Serialize(body));
    }
}
