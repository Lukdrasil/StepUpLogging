namespace Lukdrasil.StepUpLogging.Audit.EncryptedSpool;

/// <summary>
/// What the call site of an audit write sees when the spool is full and its record is dropped (ADR 0046). The
/// record is lost, logged at Critical and counted as dropped either way.
/// </summary>
public enum FullSpoolBehavior
{
    /// <summary>
    /// The audit write returns normally, so an audit endpoint that stays down does not fail the audited
    /// operations, and those operations have no audit record.
    /// </summary>
    Drop = 0,

    /// <summary>
    /// The audit write throws <see cref="AuditRecordDroppedException"/>, so an operation whose audit record was
    /// not stored does not succeed unnoticed. While the spool is full, every audited operation fails. The default.
    /// </summary>
    Throw = 1
}
