# ADR 0046 - A full spool throws at the call site by default

- Status: Accepted
- Date: 2026-12-15
- Issue: #118
- Amends: ADR 0020 D6, ADR 0016 D2 and Consequences

## Context

A full encrypted spool drops the new record: the sink returns `AuditWriteResult.Dropped`, the drop is logged at
Critical and counted, and `AuditAsync` returns normally (ADR 0020 D6, ADR 0018 D6). `AuditAsync` returns a plain
`ValueTask`, so the call site cannot tell that its record was not stored. ADR 0020 D6 chose that so a long receiver
outage does not fail every audited operation.

The spool exists so that no audit record is lost, and the quiet drop is the one place where it loses one without the
caller knowing. An application where an operation without an audit record must not succeed had to wrap the sink in one
that throws on `Dropped`. That has two faults:

- The exception leaves the sink, so `AuditTrail` counts a write failure. `audit_events_dropped_total` stays at 0 while
  records are dropped, and the alarm of ADR 0018 D7 never fires.
- `AddEncryptedSpoolAuditSink` owns the `IAuditEventSink` registration, so the consumer has to find the library's
  `ServiceDescriptor`, remove it and register the wrapper by hand.

## Decision

**D1. `EncryptedSpoolOptions.FullSpoolBehavior` decides what the call site sees: `Throw` (default) or `Drop`.** With
`Throw`, both `AuditAsync` overloads throw `AuditRecordDroppedException` for a record the full spool dropped. `Drop`
returns normally, as 9.x did. An undefined value fails host start like every other invalid spool option.

Issue #118 asked for an opt-in. The maintainer chose `Throw` as the default during the work on it: losing audit records
quietly should be a decision an application makes, not what it gets by not knowing the option.

**D2. `AuditTrail` throws, after it has counted the drop; the sink still returns `Dropped`.** The throw sits outside the
`catch` that counts write failures. So `audit_events_dropped_total` and `audit_spool_rejected_full_total` move by one
each, `audit_write_failures_total` and `audit_events_total` do not move, the companion log is not written, and the
Critical log keeps its text and its bounded rate. The option reaches `AuditTrail` as the internal
`DroppedRecordPolicy`: `AddEncryptedSpoolAuditSink` registers it from the options, `AddAuditLogging` falls back to one
that does not throw.

**D3. `AuditRecordDroppedException` carries the `EventId` and knows nothing of HTTP.** It lives in the root namespace,
because a call site meets it through `IAuditLogger<T>`. Its constructor is public so a consumer can test its own error
mapping. The host decides the status and the `Retry-After`.

**D4. Only the spool has the option, and it belongs to the application, not to the sink instance.** Without
`AddEncryptedSpoolAuditSink` a custom sink that returns `Dropped` behaves as before; its author can throw from it, or
not return `Dropped`, without help from the library. A sink that replaces or wraps the spool's after that call follows
the option too. Tying the policy to the sink's type would let a decorator around the spool turn the loss quiet again,
and would stop a test double that returns `Dropped` from exercising the application's error mapping.

**D5. The change ships as 10.0.0.** An application that upgrades without a change starts to see an exception where
`AuditAsync` returned. `MIGRATION.md` says how to handle it and how to keep the 9.x behavior.

Rejected:

- **`Drop` as the default, with `Throw` as an opt-in.** It breaks nobody, and it leaves the loss in place for every
  application that does not read about the option.
- **Throwing from the sink.** It is the wrapper's first fault: the counters would be wrong.
- **Returning `AuditWriteResult` from `AuditAsync`.** It breaks every caller and implementation of `IAuditLogger<T>`, and
  a result that is easy to ignore does not enforce the rule.
- **A setting in `StepUpLoggingOptions` or a parameter of `AddAuditLogging` for any sink.** Nothing asks for it (D4), and
  the policy in D2 leaves room to add it.
- **A bool option.** An enum names both behaviors where they are set.

## Consequences

- By default a full spool means every audited operation fails until the drain frees room. That is the outage ADR 0020
  D6 avoided. What limits it is a cap sized for the longest receiver outage and the health check, Unhealthy from half
  the cap; an application that cannot accept it sets `Drop`.
- The exception stops the operation only if the operation has not been committed yet, so an application audits
  before it commits, or inside the same transaction.
- A record is still lost. The exception tells the caller, it does not keep the record. A retried operation writes a new
  record with a new `EventId`.
- ADR 0020's fence holds: `Dropped`, and so this exception, answers only a spool at its cap. Every other failure keeps its
  own exception and its own counter.
- ADR 0016 D2 allows no `FailureMode` option, because a switch must not silence a sink's exception. This option does
  not: exceptions propagate under both values. It decides only what `Dropped`, which was never an exception, looks like
  at the call site, and the default is the loud one.
