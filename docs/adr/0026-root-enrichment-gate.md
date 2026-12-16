# ADR 0026 - Root enrichment gate

- Status: Accepted
- Date: 2026-10-08
- Amends: ADR 0005, ADR 0015, ADR 0022 D5, ADR 0024 D4 (notes only; their decisions stand)
- Amended 2026-10-09 (redaction gate): D1, D3 and D5 below; ADR 0001 and ADR 0022 D4, D5 and D7 carry their own amendments
- Amended 2026-11-27 (ADR 0038): D3 and D7 below
- Amended 2026-12-15 (ADR 0047): D2 below; wherever this ADR names `Serilog:AuditTo` as turning the gate off, only the `configure` hook does now
- Amended 2026-12-16 (ADR 0049): D2 and D6 below

## Context

The root Serilog logger is `MinimumLevel.Verbose()` so the pre-error buffer and the trigger sink see
every event they need (ADR 0003, 0005, 0015). Serilog therefore builds each event and runs every root
enricher before any sink decides whether the event goes anywhere. Most events do not: at `BaseLevel`
Warning and `StepUpLevel` Information, a Debug event is dropped by `StepUpSink` and ignored by the
buffer, the trigger sink and both bypass sinks. The before run in `docs/performance/results-root-gate.md`
measured what that costs: a dropped Debug event took 668 ns and 1360 B against 239 ns and 424 B for plain
Serilog, and the ladder in the same file puts all 936 B and about 330 of the 414 ns the pipeline adds in
the enrichers that add properties.

Raising the root minimum level would remove the cost, and more: Serilog would not build the event. It is
rejected here (D6) because it changes what `ILogger.IsEnabled(Debug)` answers through
`Microsoft.Extensions.Logging`, which is published behaviour.

## Decision

**D1. The root enrichers run only on events some sink can use.** `EnrichmentGate.Needs` is true when the
event's level is at or above `min(live switch level, StepUpLevel, Error)`, or the event carries
`IsImmediate=true` or `IsRequestSummary=true`. Each term is the lowest level a consumer of the root
reads:

- the live `LevelSwitch`: `StepUpSink` exports at `max(switch, NeverStepUp pin, category floor)`, never
  below the switch;
- `StepUpLevel`: `PreErrorBufferSink` holds the events `StepUpSink` did not export, from `StepUpLevel` up
  (ADR 0015), and replays them on an `Error`;
- `Error`: `StepUpTriggerSink` reads `Error` and `Fatal`, and the buffer flush keys on them; the floor is
  capped there, so an `Error` is always enriched even when `StepUpLevel` is `Fatal`;
- the two markers: `BypassSink.Immediate` and `BypassSink.RequestSummaries` export those events at any level.

The gate reads the live switch, so a switch lowered by Diagnostic mode or by `Trigger()` lowers the floor
with it. The floor always includes
`StepUpLevel`, never the switch alone. Without it, an `Information` event logged just before a step-up
would be judged against a switch still at Warning, skipped by the enrichers, and then exported by
`StepUpSink` after the switch dropped to Information: an exported event without `Application`, trace ids
or `ServiceVersion`. With `StepUpLevel` in the floor, the switch cannot drop to a level the gate had
skipped. The remaining window is a consumer lowering the switch below `StepUpLevel` by hand while an event
is in flight; that event is exported without the library's enrichers, once.

> **Amended (2026-10-09, redaction gate):** that window now drops the event instead of exporting it
> unenriched. `EnrichmentGate.Needs` records the event it rejects in a per-thread slot, and `StepUpSink`
> refuses an event found there (D3). An event the gate skipped is therefore never exported, whatever the
> switch is by the time `StepUpSink` runs; with the slot overwritten (D3) the old behaviour returns for that
> one event. This matters more than before because the skipped event now also lacks redaction.

**D2. The gate is off when a consumer sink sees the Verbose root.** `EnrichmentGate.For` returns an
always-true predicate when the `configure` hook is set or `Serilog:AuditTo` has an entry, because a
consumer sink added there, or an audit sink, receives every event at Verbose and expects the same
properties it always had. The decision is made once, when the logger is built. Rejected: a stage logger
that strips enrichment before a configure-hook sink, which changes what the hook receives; and leaving the
gate on with a documented limitation, which silently removes properties from a sink that did not ask.

> **Amended (2026-12-15, ADR 0047):** `Serilog:AuditTo` sinks are no longer on the root, so they no longer turn the
> gate off. Only the `configure` hook does.

> **Amended (2026-12-16, ADR 0049):** the gate is one `EnrichmentGate` singleton that `AddStepUpLogging` registers,
> off when the `configure` hook is set. The root enrichers and the request middleware both resolve it, so a second
> `AddStepUpLogging` call replaces the decision for both. Since 10.3.0 the middleware collects no fields for a
> completion event below `Warning` that the gate drops (`EnrichmentGate.Drops`, which also keeps an
> `AlwaysExportCategories` source). Accepted risk: a `Serilog:Enrich` entry or a `LogContext` push that sets
> `IsImmediate` or `IsRequestSummary` (ADR 0047) lets such an event through the gate after the middleware has
> skipped its fields, so it is exported without them. Setting those markers by hand is not a supported use.

**D3. `FromLogContext` and `AlwaysExportEnricher` run before the gate and are not gated.** `FromLogContext`
comes first, so a `SourceContext` pushed through `LogContext` is there when `AlwaysExportEnricher` reads it
(the order before this change). The latter reads only `SourceContext` and
sets `IsImmediate=true` (ADR 0024 D4); D1 lets that marker through, so the event is enriched and exported
once by `ImmediateSink`. `RedactionEnricher` stays last and ungated (ADR 0022 D5; its own gating is
separate work). The bypass logger runs the same enrichers ungated: everything that reaches it is exported.

> **Amended (2026-10-09, redaction gate):** "stays last and ungated" no longer holds. `RedactionEnricher` is
> still registered last, after the consumer hook, but behind the same predicate as the gated set
> (`ApplyRedactionEnricher` wraps it in `Enrich.When`), which `AddStepUpLoggingInternal` computes once and
> passes to both. Redaction of every event a sink can use is unchanged. Two evaluations can run for one
> event, and either one rejecting leaves the event skipped.
>
> The gate has to make sure a skipped event is never exported. `Needs` writes the rejected event to a
> `[ThreadStatic]` slot, and `StepUpSink.Emit` calls `EnrichmentGate.TakeSkipped(logEvent)` right after its
> null and disposed guard: a reference match clears the slot and refuses the event (it is neither exported
> nor handed to the buffer, which would ignore it below `StepUpLevel` anyway). A mismatch leaves the slot
> alone. The slot holds one event per thread.
>
> Preconditions: Serilog evaluates the root enrichers, the root filters and `StepUpSink` on the calling thread,
> in that order, with no thread hop before `StepUpSink` (the library's `Async` wrappers sit only on the
> inner and bypass loggers); `StepUpSink` is the first root sink; and the gate is on, which D2 limits to a
> host without the `configure` hook and without `Serilog:AuditTo`. With the gate off the slot is never written.
>
> The edge: between `Needs` rejecting event A and `StepUpSink.Emit(A)`, something on the same thread logs
> another event B through the root and B is rejected too. The root filters and a `SelfLog` handler are the
> two such places. B replaces A in the slot, so `TakeSkipped(A)` is false. A is then exported only if the
> switch has also been lowered by hand to or below A's level in those microseconds, which is the D1 window:
> A leaves unenriched and unredacted, once. B itself is refused as normal. Rejected: a per-thread ring of
> four entries, which bounds nothing and costs a lookup on every event. The slot also keeps one rejected
> event alive per thread until the next rejection (a root filter that drops it, or a disposed sink, leaves it
> there).

> **Amended (2026-11-27, ADR 0038):** with `CaptureScopesOnException` on (the default), `ThrowContextEnricher`
> runs ungated between `FromLogContext` and `AlwaysExportEnricher`. It adds only absent properties, so a
> `SourceContext` pushed through the current `LogContext` still reaches the always-export match first.

**D4. Config-declared root settings are not gated.** `Serilog:Enrich`, `Serilog:Properties`,
`Serilog:Using` and `Serilog:MinimumLevel:Override` are read by the root before the library's enrichers
and behave as before. `Serilog:MinimumLevel:Default` stays ignored: the root is Verbose after the
configuration is read (ADR 0022 D7).

**D5. A root `Serilog:Filter` sees the events the gate skips without the library's enrichers.** Filters
run after enrichment. For a sub-floor event they see no `Application`, `Environment`, trace ids or other
library property, and the `RequestPath` the ASP.NET Core hosting scope attaches is not redacted, because
`PathPropertyRedactionEnricher` is among the gated enrichers. A filter only decides; it does not export.
A filter that logs or forwards a property of such an event can read the raw path. Such a filter is the one
consumer sink the gate does not detect (D2): it sits on the root, in configuration, and declares no sink.

> **Amended (2026-10-09, redaction gate):** the same holds for application properties. With
> `RedactLogEventProperties` on, `RedactionEnricher` is gated (D3), so a root `Serilog:Filter` sees the
> string properties of a sub-floor event unredacted, a secret in `token={Token}` included. A filter that
> logs, forwards or stores such a property reads the raw value; one that only decides, the usual case, does
> not export it, and no library sink exports a skipped event (D3). A host that cannot accept this adds a sink
> through the `configure` hook, which turns the gate off (D2), or does not filter on the root. Pinned by
> `RootFilterProbe_SubFloorDebug_SeesRawSecret_NotExported`.

**D6. The root stays Verbose.** A raised root minimum with `MinimumLevel.Override` entries for
`AlwaysExportCategories` would drop the event before it is built, but `IsEnabled(Debug)` would change from
`true` to `false` for the dropped levels. It is deferred as an opt-in that needs its own decision
(`docs/performance/analysis.md` section 1).

> **Amended (2026-12-16, ADR 0049):** the root no longer stays Verbose for every category. Each framework default not
> kept in the pre-error buffer gets a root cutoff at its floor outside Diagnostic mode, so `IsEnabled` below
> `Warning` is `false` for those categories. Application categories keep the Verbose root, and the opt-in above stays
> deferred for them.

**D7. How the enrichers are applied.** `ApplyCommonEnrichers` takes a `LoggerEnrichmentConfiguration` and
makes one call per enricher on it: inside `Enrich.When`, a chained `.Enrich.` call reaches the logger
configuration and escapes the condition. The optional enrichers are a table of (flag, add) rows filtered
by the flag, which also takes the method from cyclomatic complexity 12 to 3. `ApplyRootEnrichers` wires
`FromLogContext`, the always-export enricher and then `Enrich.When(gate, ...)`; `CreateBypassLogger`
applies `FromLogContext` and then `ApplyCommonEnrichers(cfg.Enrich, ...)` directly.

> **Amended (2026-11-27, ADR 0038):** `ApplyRootEnrichers` wires `FromLogContext`, `ThrowContextEnricher`
> (when `CaptureScopesOnException` is on), the always-export enricher and then `Enrich.When(gate, ...)`.
> `CreateBypassLogger` does not add `ThrowContextEnricher`: its events were enriched on the root.

## Consequences

- Measured in `docs/performance/results-root-gate.md`: in the default configuration a dropped Debug event
  allocates 424 B, the bytes of plain Serilog (1360 B before), at 343 ns against 668 ns. With a consumer
  root sink it stays at 1360 B and about 690 ns. Held and exported events are unchanged.
- Nothing exported changes: every exported or held event is at or above the floor, or carries a marker,
  so it is enriched as before. The characterisation tests in `EnrichmentGateHostTests` pin this for manual
  switch changes, Diagnostic mode, a step-up, the pre-error flush, immediate and summary events, the
  configure hook and `Serilog:AuditTo`.
- `FromLogContext` is not gated and runs first, so a `SourceContext` or marker supplied only through the log
  context (`LogContext.PushProperty`) reaches `AlwaysExportEnricher` and the gate as before. It costs a few
  ns and no allocation on the dropped path (`docs/performance/results-root-gate.md`).
- A consumer who wants the gate and a root sink has no switch; D2 trades that for not changing what the
  sink receives.
- Enrichers a consumer registers in the `configure` hook, or in `Serilog:Enrich`, are not gated: D2 turns
  the gate off in the first case and D4 leaves the second alone.
- A change that adds a library enricher belongs in `ApplyCommonEnrichers` (the gated set) or in
  `ApplyRootEnrichers` ahead of the gate, and states which.
