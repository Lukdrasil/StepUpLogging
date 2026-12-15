# ADR 0047 - The Serilog section cannot export more than the options allow

- Status: Accepted
- Date: 2026-12-15

## Context

An application that calls `AddStepUpLogging` should have one place that decides what is logged: the `SerilogStepUp`
options and the step-up state. ADR 0005 put `Serilog:WriteTo` sinks behind the step-up gate, but three things were left:

- A sink in `Serilog:AuditTo` was still attached to the Verbose root. It exported every event at every level, all the
  time, whatever `BaseLevel` said.
- A `Serilog:MinimumLevel:Override` entry drops a category's events on the root, so the pre-error buffer and the trigger
  never see them. An override at `Fatal` even stops the category's errors from starting a step-up, which was documented
  nowhere.
- `Logging:LogLevel` has no effect, which is correct, but the README claimed in one place that it did.

## Decision

**D1. `Serilog:AuditTo` sinks sit behind the gate.** They get what `Serilog:WriteTo` sinks get: the events the step-up
exports, and the immediate events, request summaries and pre-error flushes. The sinks are built once, in one logger that
both output loggers write to, because an audit File sink takes an exclusive lock and has no `shared` argument. The bypass
logger disposes it, since it is the last to be disposed (ADR 0003).

An exception from such a sink no longer reaches the code that logged; it goes to `SelfLog`, as for any sink behind the
gate. Rejected: ignoring the section with a Warning, which loses a configured output; and failing startup. An audit trail
that must not lose a record has `IAuditLogger<T>` (ADR 0016).

**D2. `Serilog:MinimumLevel:Override` stays, with a startup Warning.** An override can only make a category quieter, so it
cannot break the rule in the title, and it is the only way to silence a category above `Warning`. The startup report
writes one Warning for each entry above the most verbose level the library can export at: `BaseLevel`, `StepUpLevel` or
the level the switch starts at (`DiagnosticLevel` in `Diagnostic`). An entry that names a switch is read under
`Serilog:LevelSwitches`. The Warning names the key and the level, and points to `CategoryFloors` up to `Warning`; above
it a floor is not valid, so the Warning says when to keep the override.

**D3. The `configure` hook is unchanged.** A sink added in code through the hook is on the root and sees every event
(ADR 0026 D2). It is a deliberate choice of the application, not a side effect of a configuration file, and the library
cannot tell a sink from an enricher there.

**D4. The marker properties stay reachable from `Serilog:Enrich`.** An enricher declared there that sets `IsImmediate` or
`IsRequestSummary` to the boolean `true`, such as a computed property, exports every event it marks. It takes the
library's own marker name on purpose, so it is the application calling `LogImmediate` by other means, not a level that
was raised by accident. A string value, the only kind `Serilog:Properties` can set, has no effect. Rejected: removing the
marker from events the library did not mark, which needs a second, private marker on every event.

## Consequences

- No level and no sink declared under `Serilog` or `Logging` makes the library export more than the options allow.
  `ConfigAuditToGatingTests` pins it. D3 and D4 are the two ways left, and both are deliberate.
- The view the output sinks are read from also carries `Serilog:LevelSwitches` and `Serilog:FilterSwitches`, so a
  `WriteTo` or `AuditTo` sink can name a switch. A `WriteTo` sink that did so stopped the host before.
- A behaviour change, shipped in 10.1.0, for an application that used `Serilog:AuditTo` to get everything at Verbose, or
  to have a sink failure thrown at the log call. See MIGRATION.md.
- `Serilog:AuditTo` no longer turns the enrichment gate off (amends ADR 0026 D2), so a dropped event costs the same with
  or without it.
