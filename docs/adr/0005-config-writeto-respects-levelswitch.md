# ADR 0005 — Configuration WriteTo sinks respect the LevelSwitch

- Status: Accepted
- Date: 2026-07-07

## Context
The root logger is `ReadFrom.Configuration(...)` then `MinimumLevel.Verbose()`. If a user
declares `"Serilog": { "WriteTo": [...] }` in appsettings, that sink attaches to the **root**
and therefore exports **everything at Verbose, permanently**, bypassing the step-up
`LevelSwitch` entirely — the opposite of the library's purpose. A surprising footgun.

## Decision
Restructure pipeline wiring so configuration-driven `WriteTo` sinks sit **inside the gated
sub-logger** (behind the `LevelSwitch`), not on the Verbose root. From configuration the root
reads only `MinimumLevel.Override` and enrichers; `WriteTo` entries are applied to the
step-up-gated inner logger. Bypass-routed events (`IsImmediate`, `IsRequestSummary`) continue
to export independently as today.

This is a **behavior change** for anyone currently relying on root `WriteTo` exporting at
Verbose. It is called out in the migration notes and covered by ADR 0006 (v2).

## Consequences
- Config sinks now honor step-up gating — consistent, least-surprise semantics.
- Migration note required: users who *wanted* always-verbose export use the immediate/summary
  bypass or `AlwaysOn` mode instead.
- Tests: a config-declared sink must NOT receive sub-step-up events when not stepped up, and
  MUST receive them once stepped up.
- The decision stands; its implementation was changed by ADR 0012 to wrap the live
  `IConfiguration` instead of snapshotting it, restoring `reloadOnChange`.

> **Amended (2026-10-08, ADR 0026):** "the root reads only `MinimumLevel.Override` and enrichers" still holds,
> but the library's own root enrichers (log context, trace and span ids, `Application`, `Environment` and
> the rest of `ApplyCommonEnrichers`) now run only on events some root sink can use, behind an enrichment
> gate. The root stays Verbose. A `Serilog:AuditTo` sink or a `configure`-hook sink on the root switches
> the gate off, so it still receives every event enriched; a root `Serilog:Filter` does not, and sees the
> events the gate skips without those properties.

> **Amended (2026-12-15, ADR 0047):** `Serilog:AuditTo` sinks sit behind the gate too.
