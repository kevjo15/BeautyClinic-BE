using Application_Layer.Common;
using Domain_Layer.Models.SaaS;

namespace Application_Layer.Interfaces;

/// <summary>
/// One sensitive operation to record. All scope/actor/time/correlation values
/// are filled in server-side by the writer; the draft only names what happened.
/// <see cref="IncludeLocation"/> is set when the operation's semantics carry a
/// location (booking, schedule); organization-level operations leave it false.
/// <see cref="PlatformScoped"/> is set for platform-user operations (account
/// anonymization) whose target has no tenant semantics — the row then carries
/// no Tenant/Organization/Location even though an ambient scope exists.
/// </summary>
public sealed record AuditEventDraft(
    string Action,
    string TargetType,
    string TargetId,
    AuditOutcome Outcome,
    string? Metadata = null,
    bool IncludeLocation = false,
    bool PlatformScoped = false);

/// <summary>
/// Append-only audit stream (ADR 0011). There is deliberately no update or
/// delete operation on this interface.
/// </summary>
public interface IAuditEventWriter
{
    /// <summary>
    /// Stages a mandatory audit row on the current unit of work so the next
    /// repository save persists it atomically with the mutation. Call this
    /// immediately before the mutating repository operation; if the mutation
    /// is abandoned afterwards, call <see cref="DiscardStaged"/>.
    /// </summary>
    void StageMandatory(AuditEventDraft draft);

    /// <summary>
    /// Detaches staged-but-unsaved audit rows after an abandoned mutation so
    /// they cannot leak into an unrelated later save.
    /// </summary>
    void DiscardStaged();

    /// <summary>
    /// Persists an audit row immediately. Failures are logged and swallowed —
    /// used for denied attempts and external-only financial events where the
    /// primary outcome already happened and cannot be made conditional.
    /// </summary>
    Task AppendBestEffortAsync(AuditEventDraft draft, CancellationToken cancellationToken);

    /// <summary>
    /// Persists an audit row immediately and throws on failure — the gate for
    /// operations that must not proceed unrecorded (e.g. customer-data export:
    /// if this row cannot be written, the file is not served).
    /// </summary>
    Task AppendRequiredAsync(AuditEventDraft draft, CancellationToken cancellationToken);
}
