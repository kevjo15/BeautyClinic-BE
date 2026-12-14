using API_Layer.Tenancy;
using Application_Layer.Commands.BookingCommands.ReconcilePaidBooking;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace API_Layer.Controllers;

/// <summary>
/// Tar emot Stripe-webhooks. Anonym (Stripe autentiserar via signatur, inte JWT) och
/// läser rå body för signaturverifiering — därför en egen controller utanför [Authorize].
/// Orphan-skydd: vid payment_intent.succeeded stäms betalningen av mot en bokning, så
/// en kund som betalar via redirect (Klarna) men aldrig kommer tillbaka ändå får sin
/// bokning (eller en automatisk återbetalning om tiden hunnit tas).
/// </summary>
[Route("api/stripe")]
[ApiController]
[AllowAnonymous]
public class StripeWebhookController : ControllerBase
{
    private readonly IStripePaymentService _stripe;
    private readonly IMediator _mediator;
    private readonly ILogger<StripeWebhookController> _logger;
    private readonly IAuditActorContext _auditActor;
    private readonly IMerchantAccountRepository _merchantAccounts;
    private readonly IBusinessScopeAccessor _scopeAccessor;
    private readonly IBusinessScopeDirectory _scopeDirectory;
    private readonly IBusinessScopeExecutionScopeFactory _executionScopes;

    public StripeWebhookController(
        IStripePaymentService stripe,
        IMediator mediator,
        ILogger<StripeWebhookController> logger,
        IAuditActorContext auditActor,
        IMerchantAccountRepository merchantAccounts,
        IBusinessScopeAccessor scopeAccessor,
        IBusinessScopeDirectory scopeDirectory,
        IBusinessScopeExecutionScopeFactory executionScopes)
    {
        _stripe = stripe;
        _mediator = mediator;
        _logger = logger;
        _auditActor = auditActor;
        _merchantAccounts = merchantAccounts;
        _scopeAccessor = scopeAccessor;
        _scopeDirectory = scopeDirectory;
        _executionScopes = executionScopes;
    }

    [HttpPost("webhook")]
    public async Task<IActionResult> Handle()
    {
        using var reader = new StreamReader(Request.Body);
        var json = await reader.ReadToEndAsync();
        var signature = Request.Headers["Stripe-Signature"].ToString();

        var result = _stripe.ParseWebhook(json, signature);
        if (result == null)
        {
            // Ogiltig signatur (eller Stripe ej konfigurerat) → avvisa.
            return BadRequest();
        }

        // ADR 0005: vid direct charges bär varje riktig betalningshändelse ett
        // anslutet konto. Händelsen måste gälla den här driftsättningens klinik —
        // annars kan en främmande händelse styra vår bokningsdata. En signatur
        // bevisar bara att Stripe skickade den, inte vem den handlar om.
        if (!await BelongsToThisClinicAsync(result.ConnectedAccountId))
        {
            _logger.LogWarning(
                "Ignorerar webhook för okänt anslutet konto {ConnectedAccountId}",
                result.ConnectedAccountId);

            // 200: händelsen är giltig men inte vår. Ett fel skulle få Stripe att
            // försöka om i evighet.
            return Ok();
        }

        switch (result.Type)
        {
            case "payment_intent.succeeded" when !string.IsNullOrWhiteSpace(result.PaymentIntentId):
                // Reconcile booking payments and compensate unrecorded no-show
                // charges. Both paths are idempotent; transient failures retry.
                // RequestingUserId=null: webhooken agerar som systemet — Stripe-signaturen
                // är auktoriseringen och PI-metadatan avgör vem bokningen tillhör.
                // Auditaktören är den verifierade integrationen, aldrig en användare.
                _auditActor.UseIntegrationActor(AuditIntegrations.StripeWebhook);
                var reconcile = await ReconcileInLocationScopeAsync(result, HttpContext.RequestAborted);
                if (reconcile.Successful)
                {
                    _logger.LogInformation(
                        "Webhook stämde av betalning {PaymentIntentId}", result.PaymentIntentId);
                }
                else
                {
                    _logger.LogWarning(
                        "Webhook-avstämning för {PaymentIntentId}: {Reason}",
                        result.PaymentIntentId, reconcile.Error);

                    if (reconcile.FailureType == Domain_Layer.Common.OperationFailureType.ExternalDependency)
                    {
                        // Kvittera inte ett transient/infrastrukturfel. Stripe får leverera
                        // om samma signerade event och reconciliation är idempotent.
                        return StatusCode(StatusCodes.Status500InternalServerError);
                    }
                }
                break;
            case "payment_intent.payment_failed":
                _logger.LogWarning("Stripe payment failed for payment {PaymentIntentId}", result.PaymentIntentId);
                break;
            default:
                _logger.LogInformation("Received Stripe event {EventType}", result.Type);
                break;
        }

        // Verifierade, terminalt hanterade events kvitteras. Transienta reconciliation-
        // fel returnerade ovan 500 så Stripe kan leverera om dem.
        return Ok();
    }

    /// <summary>
    /// Kör avstämningen under den salong betalningen skapades för.
    ///
    /// Webhooken kommer från Stripe, inte från webbläsaren, så den bär ingen
    /// <c>X-Booking-Location</c>. Utan det här körs den i det scope middleware
    /// föll tillbaka på — standardsalongen — och en kund som betalat på en
    /// filial med en omdirigeringsmetod och aldrig kommit tillbaka får sin
    /// bokning på fel salong. Hela avstämningen körs om i rätt scope, inte bara
    /// stämplingen, så att tidskontroll, behörighet och krockdetektering också
    /// gäller rätt salong.
    ///
    /// Platsen kommer ur det signerade eventets metadata och är serverstämplad
    /// vid betalningens skapande — men den kontrolleras ändå mot den här
    /// driftsättningens aktiva platser innan den används.
    /// </summary>
    private async Task<Domain_Layer.Common.OperationResult<Domain_Layer.Models.BookingModel>>
        ReconcileInLocationScopeAsync(StripeWebhookResult result, CancellationToken cancellationToken)
    {
        var command = new ReconcilePaidBookingCommand(result.PaymentIntentId!, null);
        var current = _scopeAccessor.Current;

        if (result.LocationId is null || result.LocationId == current.LocationId)
        {
            // Ingen plats i metadatan (betalning skapad före fältet) eller redan
            // rätt scope. Beteendet är då oförändrat.
            return await _mediator.Send(command, cancellationToken);
        }

        var scopes = await _scopeDirectory.GetActiveLocationScopesAsync(cancellationToken);
        var target = scopes.FirstOrDefault(scope =>
            scope.LocationId == result.LocationId &&
            scope.TenantId == current.TenantId &&
            scope.OrganizationId == current.OrganizationId);

        if (target is null)
        {
            _logger.LogWarning(
                "Betalning {PaymentIntentId} pekar på plats {LocationId} som inte är aktiv i den här kliniken — stämmer av i standardscopet",
                result.PaymentIntentId, result.LocationId);
            return await _mediator.Send(command, cancellationToken);
        }

        using var executionScope = _executionScopes.CreateScope(target);
        var provider = executionScope.ServiceProvider;

        // Auditaktören är scopad, så integrationen måste sättas om i det nya scopet.
        provider.GetRequiredService<IAuditActorContext>()
            .UseIntegrationActor(AuditIntegrations.StripeWebhook);

        return await provider.GetRequiredService<IMediator>().Send(command, cancellationToken);
    }

    private async Task<bool> BelongsToThisClinicAsync(string? connectedAccountId)
    {
        if (string.IsNullOrWhiteSpace(connectedAccountId))
        {
            return false;
        }

        return await _merchantAccounts.FindByStripeAccountIdAsync(connectedAccountId) is not null;
    }
}
