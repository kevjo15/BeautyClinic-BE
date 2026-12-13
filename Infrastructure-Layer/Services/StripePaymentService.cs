using Application_Layer.DTOs;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Microsoft.Extensions.Logging;
using Stripe;

namespace Infrastructure_Layer.Services
{
    /// <summary>
    /// Stripe.net-baserad implementation av kort-på-fil. Registreras endast när
    /// Stripe:SecretKey finns (annars NullStripePaymentService). All kortdata bor hos
    /// Stripe; vi hanterar bara customer-/paymentMethod-id och verifierade webhooks.
    /// </summary>
    public class StripePaymentService : IStripePaymentService
    {
        private readonly StripeClient _client;
        private readonly string _webhookSecret;
        private readonly ILogger<StripePaymentService> _logger;
        private readonly HashSet<string> _legacyPlatformPaymentIntentIds;

        public StripePaymentService(string secretKey, string? webhookSecret, ILogger<StripePaymentService> logger,
            IEnumerable<string>? legacyPlatformPaymentIntentIds = null)
            : this(new StripeClient(secretKey), webhookSecret, logger, legacyPlatformPaymentIntentIds)
        {
        }

        public StripePaymentService(StripeClient client, string? webhookSecret, ILogger<StripePaymentService> logger,
            IEnumerable<string>? legacyPlatformPaymentIntentIds = null)
        {
            _client = client;
            _webhookSecret = webhookSecret ?? string.Empty;
            _logger = logger;
            _legacyPlatformPaymentIntentIds = new HashSet<string>(
                legacyPlatformPaymentIntentIds ?? [], StringComparer.Ordinal);
        }

        public bool IsConfigured => true;

        /// <summary>
        /// ADR 0005: direct charges. Varje anrop utförs "på" klinikens anslutna
        /// konto, så betalningen, kortet och återbetalningen tillhör kliniken —
        /// plattformen är aldrig i penningflödet.
        /// </summary>
        private static RequestOptions For(string connectedAccountId, string? idempotencyKey = null)
        {
            if (string.IsNullOrWhiteSpace(connectedAccountId))
            {
                throw new ArgumentException(
                    "A connected account is required for every Stripe call.", nameof(connectedAccountId));
            }

            return new RequestOptions
            {
                StripeAccount = connectedAccountId,
                IdempotencyKey = idempotencyKey,
            };
        }

        public async Task<string> EnsureCustomerAsync(
            string connectedAccountId, string userId, string? email, string? name,
            string? existingCustomerId, CancellationToken ct)
        {
            if (!string.IsNullOrWhiteSpace(existingCustomerId))
            {
                return existingCustomerId;
            }

            var customerService = new CustomerService(_client);
            var customer = await customerService.CreateAsync(new CustomerCreateOptions
            {
                Email = email,
                Name = name,
                Metadata = new Dictionary<string, string> { ["userId"] = userId },
            }, For(connectedAccountId), ct);

            return customer.Id;
        }

        public async Task<string> CreateSetupIntentAsync(
            string connectedAccountId, string customerId, CancellationToken ct)
        {
            var service = new SetupIntentService(_client);
            var intent = await service.CreateAsync(new SetupIntentCreateOptions
            {
                Customer = customerId,
                PaymentMethodTypes = ["card"],
                Usage = "off_session", // vi ska kunna dra kortet senare utan kunden närvarande
            }, For(connectedAccountId), ct);

            return intent.ClientSecret;
        }

        public async Task<PaymentIntentResult> CreatePaymentIntentAsync(
            string connectedAccountId, string customerId, long amountMinorUnit, string currency,
            string description, IDictionary<string, string>? metadata, CancellationToken ct)
        {
            var service = new PaymentIntentService(_client);
            var intent = await service.CreateAsync(new PaymentIntentCreateOptions
            {
                Amount = amountMinorUnit,
                Currency = currency,
                Customer = customerId,
                Description = description,
                Metadata = metadata == null ? null : new Dictionary<string, string>(metadata),
                // Explicit lista: kort (inkl. Google Pay/Apple Pay-wallets) + Klarna + Amazon Pay.
                // Klarna och Amazon Pay är redirect-metoder — FE skickar return_url vid
                // confirmPayment och /payment-return slutför bokningen.
                PaymentMethodTypes = ["card", "klarna", "amazon_pay"],
                // Spara kortet på customern så det kan återanvändas / no-show-debiteras.
                // Sätts per metod: Klarna stödjer inte off_session-sparande.
                PaymentMethodOptions = new PaymentIntentPaymentMethodOptionsOptions
                {
                    Card = new PaymentIntentPaymentMethodOptionsCardOptions
                    {
                        SetupFutureUsage = "off_session",
                    },
                },
            }, For(connectedAccountId), ct);

            return new PaymentIntentResult(intent.ClientSecret, intent.Id);
        }

        public async Task<PaymentIntentInfo?> GetPaymentIntentAsync(
            string connectedAccountId, string paymentIntentId, CancellationToken ct)
        {
            if (_legacyPlatformPaymentIntentIds.Contains(paymentIntentId))
            {
                return null;
            }

            try
            {
                // Expandera latest_charge: PI:ns status förblir "succeeded" efter refund,
                // så återbetalning måste läsas från chargen.
                var intent = await new PaymentIntentService(_client).GetAsync(paymentIntentId,
                    new PaymentIntentGetOptions { Expand = ["latest_charge"] }, For(connectedAccountId), ct);
                var refunded = intent.LatestCharge is { } charge
                    && (charge.Refunded || charge.AmountRefunded > 0);
                return new PaymentIntentInfo(intent.Status, intent.AmountReceived, refunded,
                    intent.Metadata ?? new Dictionary<string, string>(), intent.LatestCharge?.AmountRefunded ?? 0);
            }
            catch (StripeException ex)
            {
                _logger.LogWarning(ex, "Could not fetch payment intent {PaymentIntentId}", paymentIntentId);
                return null;
            }
        }

        public async Task<StripeRefundResult> RefundAsync(
            string connectedAccountId, string paymentIntentId, long? amountMinorUnit,
            string idempotencyKey, CancellationToken ct)
        {
            if (_legacyPlatformPaymentIntentIds.Contains(paymentIntentId))
            {
                return new StripeRefundResult(false,
                    "Kontakta salongen för hjälp med återbetalningen av den här äldre betalningen.");
            }

            try
            {
                var options = new RefundCreateOptions { PaymentIntent = paymentIntentId };
                if (amountMinorUnit.HasValue) options.Amount = amountMinorUnit.Value;

                await new RefundService(_client).CreateAsync(
                    options, For(connectedAccountId, idempotencyKey), ct);
                return new StripeRefundResult(true, null);
            }
            catch (StripeException ex)
            {
                _logger.LogWarning(ex, "Refund failed for payment intent {PaymentIntentId}", paymentIntentId);
                return new StripeRefundResult(false, ex.StripeError?.Message ?? "Återbetalningen misslyckades.");
            }
        }

        public async Task<SetupIntentInfo?> GetSetupIntentAsync(string connectedAccountId, string setupIntentId, CancellationToken ct)
        {
            try
            {
                var intent = await new SetupIntentService(_client).GetAsync(setupIntentId,
                    new SetupIntentGetOptions { Expand = ["payment_method"] }, For(connectedAccountId), ct);
                var card = intent.PaymentMethod?.Card;
                return new SetupIntentInfo(intent.Status, intent.CustomerId, intent.PaymentMethodId,
                    card is null ? null : new CardDetails(card.Brand, card.Last4));
            }
            catch (StripeException ex)
            {
                _logger.LogWarning(ex, "Could not verify saved-card setup {SetupIntentId}", setupIntentId);
                return null;
            }
        }

        public async Task<CardDetails?> GetCardDetailsAsync(
            string connectedAccountId, string paymentMethodId, CancellationToken ct)
        {
            try
            {
                var service = new PaymentMethodService(_client);
                var pm = await service.GetAsync(paymentMethodId, null, For(connectedAccountId), ct);
                return pm.Card == null ? null : new CardDetails(pm.Card.Brand, pm.Card.Last4);
            }
            catch (StripeException ex)
            {
                _logger.LogWarning(ex, "Could not fetch card details for payment method {PaymentMethodId}", paymentMethodId);
                return null;
            }
        }

        public async Task<StripeChargeResult> ChargeOffSessionAsync(
            string connectedAccountId, string customerId, string paymentMethodId, long amountMinorUnit,
            string currency, string description, IDictionary<string, string>? metadata,
            string idempotencyKey, CancellationToken ct)
        {
            try
            {
                var service = new PaymentIntentService(_client);
                if (metadata is null || !metadata.TryGetValue("bookingId", out var bookingIdText) ||
                    !Guid.TryParse(bookingIdText, out var bookingId) || bookingId == Guid.Empty)
                    return new StripeChargeResult(false, null, null, "Avgiftens bokning kunde inte verifieras.");

                // Stripe v1 can prune request keys after 24h. Search the retained
                // payment objects, on this merchant/customer, before any Create.
                // The caller holds the shared booking lock through this method.
                PaymentIntent? previous = null;
                string? cursor = null;
                var complete = false;
                for (var pageNumber = 0; pageNumber < 20; pageNumber++)
                {
                    var page = await service.ListAsync(new PaymentIntentListOptions
                    {
                        Customer = customerId, Limit = 100, StartingAfter = cursor,
                        Expand = ["data.latest_charge"]
                    }, For(connectedAccountId), ct);
                    foreach (var candidate in page.Data)
                    {
                        if (!candidate.Metadata.TryGetValue("bookingId", out var candidateId) ||
                            !Guid.TryParse(candidateId, out var parsed) || parsed != bookingId) continue;
                        if (previous is not null || !NoShowFeePayment.IsFee(candidate.Metadata))
                            return FeeNeedsReview(candidate);
                        previous = candidate;
                    }
                    if (!page.HasMore) { complete = true; break; }
                    var next = page.Data.LastOrDefault()?.Id;
                    if (string.IsNullOrWhiteSpace(next) || next == cursor) break;
                    cursor = next;
                }
                if (!complete)
                    return new StripeChargeResult(false, null, null,
                        "Avgiftshistoriken kunde inte kontrolleras fullständigt. Kontakta ansvarig.");
                if (previous is not null)
                {
                    // Match identity before amount/card: changed settings must
                    // block a new charge rather than hide an earlier payment.
                    var scopeMatches = previous.Metadata.Count == 1 ||
                        new[] { "tenantId", "organizationId", "locationId" }.All(key =>
                            metadata.TryGetValue(key, out var expected) &&
                            previous.Metadata.TryGetValue(key, out var actual) && expected == actual);
                    if (!scopeMatches || previous.Status != "succeeded" || previous.Amount != amountMinorUnit ||
                        !string.Equals(previous.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
                        previous.PaymentMethodId != paymentMethodId ||
                        previous.LatestCharge is { Refunded: true } or { AmountRefunded: > 0 })
                        return FeeNeedsReview(previous);
                    return new StripeChargeResult(true, previous.Id, previous.Status, null);
                }
                var intent = await service.CreateAsync(new PaymentIntentCreateOptions
                {
                    Amount = amountMinorUnit,
                    Currency = currency,
                    Customer = customerId,
                    PaymentMethod = paymentMethodId,
                    Confirm = true,
                    OffSession = true, // kunden är inte närvarande — Stripe hoppar 3DS där det går
                    Description = description,
                    Metadata = metadata == null ? null : new Dictionary<string, string>(metadata),
                }, For(connectedAccountId, idempotencyKey), ct);

                var succeeded = intent.Status == "succeeded";
                return new StripeChargeResult(succeeded, intent.Id, intent.Status,
                    succeeded ? null : $"Betalningen kunde inte slutföras (status: {intent.Status}).");
            }
            catch (StripeException ex)
            {
                // Vanligast: kortet nekades eller kräver 3DS som inte kan göras off-session.
                _logger.LogWarning(ex, "Off-session charge failed for customer {CustomerId}", customerId);
                return new StripeChargeResult(false, ex.StripeError?.PaymentIntent?.Id, "failed",
                    ex.StripeError?.Message ?? "Kortet kunde inte debiteras.");
            }
        }

        private static StripeChargeResult FeeNeedsReview(PaymentIntent intent) => new(false, intent.Id, intent.Status,
            "En tidigare avgiftsbetalning behöver stämmas av. Kontakta ansvarig innan ett nytt försök.");

        public StripeWebhookResult? ParseWebhook(string json, string signatureHeader)
        {
            try
            {
                // throwOnApiVersionMismatch: false → webhooken avvisas inte om Stripe-kontots
                // API-version skiljer sig från SDK:ns (annars kan riktiga events tyst felas).
                var stripeEvent = EventUtility.ConstructEvent(
                    json, signatureHeader, _webhookSecret, throwOnApiVersionMismatch: false);

                string? bookingId = null;
                string? paymentIntentId = null;
                Guid? locationId = null;
                if (stripeEvent.Data.Object is PaymentIntent pi)
                {
                    paymentIntentId = pi.Id;
                    pi.Metadata?.TryGetValue("bookingId", out bookingId);

                    // Salongen betalningen skapades för. Den ligger i det
                    // signerade eventet, så avstämningen behöver ingen extra
                    // förfrågan till Stripe för att veta vilken filial det gäller.
                    if (pi.Metadata is not null &&
                        pi.Metadata.TryGetValue("locationId", out var locationValue) &&
                        Guid.TryParse(locationValue, out var parsedLocationId))
                    {
                        locationId = parsedLocationId;
                    }
                }

                // event.account säger vilket anslutet konto händelsen gäller. Vid
                // direct charges kommer varje riktig betalningshändelse därifrån.
                return new StripeWebhookResult(
                    stripeEvent.Type, paymentIntentId, bookingId, null, stripeEvent.Account, locationId);
            }
            catch (StripeException ex)
            {
                _logger.LogWarning(ex, "Rejected Stripe webhook with invalid signature");
                return null;
            }
        }
    }
}
