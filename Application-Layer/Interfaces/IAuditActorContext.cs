using Application_Layer.Common;

namespace Application_Layer.Interfaces;

/// <summary>
/// Per-request audit actor resolution (ADR 0011). By default the actor is
/// derived from the resolved business scope (authenticated user, or System
/// when the scope has no user). A verified non-user entry point — currently
/// only the signature-authenticated Stripe webhook — overrides the actor
/// once, before dispatching commands.
/// </summary>
public interface IAuditActorContext
{
    AuditActor? OverrideActor { get; }

    void UseIntegrationActor(string integrationName);
}
