namespace Lukdrasil.StepUpLogging;

/// <summary>
/// Thrown by <see cref="IAuditLogger{T}"/> when the encrypted spool is full and dropped the record, unless
/// <see cref="Audit.EncryptedSpool.EncryptedSpoolOptions.FullSpoolBehavior"/> is
/// <see cref="Audit.EncryptedSpool.FullSpoolBehavior.Drop"/> (ADR 0046). The record is lost and no companion
/// log was written for it.
/// </summary>
/// <remarks>
/// The drop is already counted on <c>audit_events_dropped_total</c> when this is thrown; it is not a write
/// failure and does not move <c>audit_write_failures_total</c>. The condition is transient: a later audit write
/// succeeds once the sink has room again, so a web host can answer 503 with <c>Retry-After</c>.
/// </remarks>
/// <param name="eventId">The <see cref="AuditEvent.EventId"/> the library gave the dropped record.</param>
public sealed class AuditRecordDroppedException(Guid eventId) : Exception(
    $"Audit record {eventId} was dropped by the audit sink and is not stored anywhere. The audited operation has no audit record.")
{
    /// <summary>
    /// The <see cref="AuditEvent.EventId"/> the library gave the dropped record. Auditing the operation again
    /// writes a new record with an id of its own.
    /// </summary>
    public Guid EventId { get; } = eventId;
}
