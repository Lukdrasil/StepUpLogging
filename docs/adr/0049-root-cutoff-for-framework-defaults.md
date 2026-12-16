# ADR 0049 - Root cutoff for framework defaults

- Status: Accepted
- Date: 2026-12-16
- Amends: ADR 0026 (the root stays Verbose), ADR 0029 (framework defaults)

## Context

The root logger is `MinimumLevel.Verbose()` so the pre-error buffer and the trigger see every event (ADR 0026). So
`ILogger.IsEnabled` is true at every level for every category, and .NET builds every framework event. A framework default
(ADR 0029) that is not kept in the buffer then drops every event below its floor in `StepUpSink`. Those events
are never exported, held or able to trigger outside Diagnostic mode. Building them anyway is measured in
[results-net11-refresh.md](../performance/results-net11-refresh.md):

- One factory `HttpClient` call costs 8.0 us and 25 KB, against 0.7 us and 2.6 KB when its four log events are not
  built.
- An ASP.NET Core hosting Information event costs 460 ns and 1568 B, against 26 ns and 120 B.

`docs/performance/analysis.md` deferred raising the root for every category, because that would break the pre-error
buffer for application categories and change `IsEnabled` for them.

## Decision

D1. For each framework default that is not kept in the pre-error buffer, the library adds a root cutoff: a Serilog
`MinimumLevel.Override` for its prefix, bound to a `LoggingLevelSwitch` at the default's floor. Serilog then drops a
call below the cutoff before it builds the event. Defaults kept in the buffer (Cors, Yarp) get no cutoff.

D2. A root cutoff is never stricter than `CategoryPolicy` for any source under it:

- A `CategoryFloors` or `AlwaysExportCategories` key equal to or above the default's prefix removes that cutoff,
  because a user floor decides before a framework default.
- A `CategoryFloors` or `AlwaysExportCategories` key below the prefix gets its own Verbose cutoff. Serilog picks the
  longest matching override, so those sources still reach the policy.
- `FrameworkCategoryDefaults: None` and AlwaysOn mode produce no cutoffs.
- Warnings and Errors are never cut, so the trigger and `NeverTriggerCategories` are unaffected.

D3. While Diagnostic mode is active, every cutoff switch is at Verbose. The controller sets each switch to its floor
when Diagnostic mode ends. Diagnostic mode starts only at startup, so that is the only transition.

D4. `CategoryPolicy` computes the cutoffs, because it is the one reader of the category options. The controller owns
the switches, and `StepUpPipeline` registers the cutoffs on the root before it reads the `Serilog` section. So a
`Serilog:MinimumLevel:Override` entry for the same key replaces the library's cutoff. There is no new option: the
existing category options already express every case.

> **Amended (2026-12-16, 10.3.0 review):** "for the same key" was too narrow. Serilog applies the longest matching
> `MinimumLevel.Override` key, so a cutoff or carve-out below a user's key beat it: a user
> `Microsoft.AspNetCore: Error` let Hosting Warnings through, and in Diagnostic mode the open cutoffs overrode it.
> `CategoryPolicy.RootCutoffs` now takes the keys under `Serilog:MinimumLevel:Override` and returns no cutoff or
> carve-out whose prefix is equal to or below one of them (the `CategoryPrefix` rule). A user key strictly below a
> cutoff's prefix keeps the cutoff, since the user's longer key already wins for its sources. The controller owns
> switches only for the cutoffs returned, and the startup summary names only those.

> **Amended (2026-12-16, 10.3.0 review):** with the `configure` hook set the library registers no root cutoffs, and
> the startup summary says `root cutoffs none`. A consumer root sink added through the hook sees every event, as it did
> before 10.3.0. This matches ADR 0026 D2, which turns the enrichment gate off for the same reason.

## Consequences

- `ILogger.IsEnabled` below the floor is false for the cut categories outside Diagnostic mode. That is the true answer,
  since those events could never leave the process. A consumer that depends on it being true sets a `CategoryFloors`
  entry at Verbose for the prefix, or `FrameworkCategoryDefaults: None`.
- A root `Serilog:Filter` no longer sees cut events.
- The application categories keep a Verbose root. The deferred note in `analysis.md` stays deferred for them.
