# ADR 0046 - A consumer can opt in to an exception when a full spool drops its record

- Status: Accepted
- Date: 2026-12-15
- Issue: #118
- Amends: ADR 0020 D6

## Context

A full encrypted spool drops the new record: the sink returns `AuditWriteResult.Dropped`, the drop is logged at
Critical and counted, and `AuditAsync` returns normally (ADR 0020 D6, ADR 0018 D6). `AuditAsync` returns a plain
`ValueTask`, so the call site cannot tell that its record was not stored. ADR 0020 D6 chose that so a long receiver
outage does not fail every audited operation, and it stays the right default.

Some applications have the opposite rule: an operation without an audit record must not succeed. The only way to get
that was to wrap the sink in one that throws on `Dropped`. That has two faults:

- The exception leaves the sink, so `AuditTrail` counts a write failure. `audit_events_dropped_total` stays at 0 while
  records are dropped, and the alarm of ADR 0018 D7 never fires.
- `AddEncryptedSpoolAuditSink` owns the `IAuditEventSink` registration, so the consumer has to find the library's
  `ServiceDescriptor`, remove it and register the wrapper by hand.

## Decision

**D1. `EncryptedSpoolOptions.FullSpoolBehavior` decides what the call site sees: `Drop` (default) or `Throw`.** With
`Throw`, both `AuditAsync` overloads throw `AuditRecordDroppedException` for a record the full spool dropped. An
undefined value fails host start like every other invalid spool option. With `Drop` nothing changes.

**D2. `AuditTrail` throws, after it has counted the drop; the sink still returns `Dropped`.** The throw sits outside the
`catch` that counts write failures. So `audit_events_dropped_total` and `audit_spool_rejected_full_total` move by one
each, `audit_write_failures_total` and `audit_events_total` do not move, the companion log is not written, and the
Critical log keeps its text and its bounded rate. The option reaches `AuditTrail` as the internal
`DroppedRecordPolicy`: `AddEncryptedSpoolAuditSink` registers it from the options, `AddAuditLogging` falls back to one
that does not throw.

**D3. `AuditRecordDroppedException` carries the `EventId` and knows nothing of HTTP.** It lives in the root namespace,
because a call site meets it through `IAuditLogger<T>`. Its constructor is public so a consumer can test its own error
mapping. The host decides the status and the `Retry-After`.

**D4. Only the spool has the option.** A consumer that writes its own sink can throw from it, or not return `Dropped`,
without help from the library.

Rejected:

- **Throwing from the sink.** It is the wrapper's first fault: the counters would be wrong.
- **Returning `AuditWriteResult` from `AuditAsync`.** It breaks every caller and implementation of `IAuditLogger<T>`, and
  a result that is easy to ignore does not enforce the rule.
- **A setting in `StepUpLoggingOptions` or a parameter of `AddAuditLogging` for any sink.** Nothing asks for it (D4), and
  the policy in D2 leaves room to add it.
- **A bool option.** An enum names both behaviors where they are set.

## Consequences

- With `Throw`, a full spool means every audited operation fails until the drain frees room. That is the outage ADR 0020
  D6 avoids by default; an application that opts in chooses it.
- The exception stops the operation only if the operation has not been committed yet, so such an application audits
  before it commits, or inside the same transaction.
- A record is still lost. The exception tells the caller, it does not keep the record. A retried operation writes a new
  record with a new `EventId`.
- ADR 0020's fence holds: `Dropped`, and so this exception, answers only a spool at its cap. Every other failure keeps its
  own exception and its own counter.
- A test that replaces the sink after `AddEncryptedSpoolAuditSink` keeps the application's policy, so a test double that
  returns `Dropped` throws as the real sink would.
