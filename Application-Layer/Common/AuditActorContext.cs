using Application_Layer.Interfaces;

namespace Application_Layer.Common;

public sealed class AuditActorContext : IAuditActorContext
{
    public AuditActor? OverrideActor { get; private set; }

    public void UseIntegrationActor(string integrationName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(integrationName);

        if (OverrideActor != null)
        {
            throw new InvalidOperationException("The audit actor has already been overridden.");
        }

        OverrideActor = AuditActor.ForIntegration(integrationName);
    }
}
