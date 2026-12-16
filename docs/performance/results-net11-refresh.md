# Results: .NET 11 refresh and framework events

The Logging and Audit suites re-run at `2126cae` on .NET 11, 108 `src/` commits after
[results-final.md](results-final.md), plus three new classes for paths no row measured: framework log events,
factory `HttpClient` calls and the throw-site handler.

- Commit: `2126cae` (benchmarks as on this branch).
- Date: 2026-12-16. Machine on AC power, desktop session running, load average 1.3 before the run.
- Command, from the repository root:

```bash
dotnet run -c Release -f net11.0 --project tests/Lukdrasil.StepUpLogging.Benchmarks -- \
  --anyCategories Logging Audit --job short --exporters github json
```

```
BenchmarkDotNet v0.16.0-preview.2, Linux Omarchy
AMD Ryzen 9 9900X 0.61GHz, 1 CPU, 24 logical and 12 physical cores
.NET SDK 11.0.101
  [Host]   : .NET 11.0.1 (11.0.1, 11.0.126.57004), X64 RyuJIT x86-64-v4
  ShortRun : .NET 11.0.1 (11.0.1, 11.0.126.57004), X64 RyuJIT x86-64-v4
```

The machine and the runtime both differ from [baseline.md](baseline.md) and [results-final.md](results-final.md)
(Intel i7-12700H, .NET 10), so no time here is compared with a time there. Allocations and ratios against a
baseline row of the same run are compared. The trust rules of [baseline.md](baseline.md) apply: ShortRun, a
difference under 25 % between two rows is unresolved.

## Changes to the benchmark project

- BenchmarkDotNet 0.15.8 to 0.16.0-preview.2: 0.15.8 throws `GetRuntimeVersion not implemented for NotRecognized`
  in its SDK validator on .NET 11, and 0.16.0 has no stable release yet.
- `AuditBenchmarks` sets `ClientIpAudit` to `Full`: since ADR 0042 the default is `Off`, so the `WithHttpContext`
  rows failed their own check (no client address on the record) and reported `NA`. The smoke test runs only the
  first parameter value, so it did not catch this.
- `BenchmarkFixtures.BuildHost` takes an optional service registration, for the HTTP client.
- New: `FrameworkEventBenchmarks`, `OutboundCallBenchmarks`, `ThrowContextBenchmarks`, all in the smoke test.

## No regression on the logging path

| Row | results-final (after) | This run |
|---|---|---|
| `PipelineBenchmarks.DebugDropped`, Default | 424 B | 424 B, ratio 1.43 to plain Serilog |
| `PipelineBenchmarks.MelDebugDropped`, Default | 408 B | 408 B |
| `PipelineBenchmarks.InformationHeld`, Default | 1.33 KB | 1360 B |
| `PipelineBenchmarks.WarningExported`, Default | 1.33 KB | 1360 B |
| `StepUpSinkBenchmarks`, every row | 0 B | 0 B, 10 to 32 ns |
| `PreErrorBufferSinkBenchmarks.Hold`, 4096 traces | 224 B | 224 B |
| `RequestLoggingBenchmarks`, 4 headers, summary off / on | 5.39 KB / 8.19 KB | 5.52 KB / 8.77 KB |
| `RequestLoggingBenchmarks`, 32 headers, summary off / on | 9.98 KB / 12.78 KB | 10.11 KB / 13.35 KB |

A request allocates about 130 B more, and about 580 B more with `AlwaysLogRequestSummary`, than in October; the
features added since (client kind, token ids, completion receipt, ADR 0043 to 0045) are the likely cause, not
measured separately.

## New rows

### Framework events the defaults drop (`FrameworkEventBenchmarks`)

Both categories have a framework default with a Warning floor that is not kept in the buffer (ADR 0029), so
neither event is ever exported or held outside Diagnostic mode. `RootOverride` adds
`Serilog:MinimumLevel:Override` at Warning for both, which the root reads, so Serilog drops the call before it
builds the event.

| Event | Default | RootOverride |
|---|---|---|
| Hosting "Request starting", Information, 9 properties | 460 ns, 1568 B | 26 ns, 120 B |
| Routing "Request matched endpoint", Debug, 1 property | 163 ns, 352 B | 13 ns, 32 B |

The Information event is enriched as well: the enrichment gate (ADR 0026) looks at the level only, and
Information is above its floor, so the event gets every root enricher before `StepUpSink` drops it on the
category floor.

### One factory `HttpClient` call (`OutboundCallBenchmarks`)

An in-memory primary handler, so no socket is in the number. The factory's logging handlers write two
Information and two Trace header events per call under `System.Net.Http.HttpClient`; the library drops all four.

| Scenario | 0 extra headers | 8 extra headers |
|---|---|---|
| Plain Serilog at Information, `System.Net.Http.HttpClient` at Warning | 669 ns, 2.55 KB | 701 ns, 2.74 KB |
| `AddStepUpLogging()`, defaults | 8,008 ns, 25.09 KB | 8,343 ns, 26.98 KB |
| `AddStepUpLogging()` with the root override at Warning | 704 ns, 2.55 KB | 683 ns, 2.74 KB |
| `AddStepUpLogging()` with `AlwaysLogOutboundRequestSummary` | 8,904 ns, 28.02 KB | 9,725 ns, 29.91 KB |

The library's defaults make an outbound call about 11x slower and 10x larger in allocations than the same call
with the four events never built, for events nobody can export. With the override the library costs nothing
measurable on this path. The outbound summary itself adds about 0.9 to 1.4 us and 3 KB.

### A thrown exception (`ThrowContextBenchmarks`)

| `CaptureScopesOnException` | Throw and catch, one `LogContext` property open |
|---|---|
| off | 587 ns, 192 B |
| on (the default) | 879 ns, 466 B |

The handler adds 292 ns and 274 B to every first-chance exception in the process, logged or not (+50 %).

### C3: leaner throw-site capture (pending central run)

`ThrowContextEnricher` now records only the execution context per throw and skips a throw site whose execution
context is the one already recorded for that exception. `ThrowContextBenchmarks` gains `ThrowThroughTenAsyncFrames`:
one exception thrown in the innermost of 10 async frames, rethrown by each. Numbers are pending the central
`--job short` run on .NET 11.

| `CaptureScopesOnException` | Row | Before | After |
|---|---|---|---|
| off | `ThrowAndCatch` | pending | pending |
| on (the default) | `ThrowAndCatch` | pending | pending |
| off | `ThrowThroughTenAsyncFrames` | pending | pending |
| on (the default) | `ThrowThroughTenAsyncFrames` | pending | pending |

## Improvement candidates, ranked

Ranked by measured size times how often the path runs. A static review of the code since `2271e62` supplied
the candidates; only C1 and C3 are measured here, the rest are **Hypothesis**.

| # | Candidate | Evidence | Behaviour change |
|---|---|---|---|
| C1 | Raise the root for the framework defaults that are not kept in the buffer: a `MinimumLevel.Override` per prefix, bound to a `LoggingLevelSwitch` at the floor that the controller opens to Verbose while Diagnostic mode is active. | Measured: 8.0 us to 0.7 us and 25 KB to 2.6 KB per outbound call; 460 ns to 26 ns per hosting event, 163 ns to 13 ns per routing event. | `ILogger.IsEnabled` below Warning becomes false for those prefixes, which is the true answer outside Diagnostic mode. Needs an ADR: precedence with `CategoryFloors` (a user floor decides first), `AlwaysExportCategories` and `DiagnosticExemptCategories` under those prefixes, `FrameworkCategoryDefaults` off, AlwaysOn mode, and the `StartupReport` warning for overrides. The narrowed form of the deferred "raised root" in [analysis.md](analysis.md). |
| C2 | Let the enrichment gate skip an event whose category verdict drops it and keeps it out of the buffer. | Hypothesis: about 300 ns and 0.9 KB per such event (the enrichment cost in `DroppedPathBenchmarks`). C1 removes most of these events; C2 still covers user floors with `PreErrorBufferExcludeCategories`. | None for exported or held events. |
| C3 | `ThrowContextEnricher`: store only the `ExecutionContext` (it already restores `LogContext`) and skip a site whose context is the same reference as one already recorded. | Measured cost to cut: 292 ns and 274 B per throw. | None intended; replay order unchanged. |
| C4 | Return early from the request-logging enrichment when the completion event will be dropped (excluded paths such as `/health`). | Hypothesis: most of the 3.8 us and 5.5 KB of a request row, per probe. Needs a row with an excluded path. | A request that steps up mid-flight logs without its fields. |
| C5 | Per-request allocations: redact path, user agent and forwarded-for once per request, loops instead of LINQ in `ClientKind` and `ExcludedPaths`, the `RequestDelegate` overload of `Use`. | Hypothesis: a few hundred bytes per request, with redaction patterns set. | None. |

Not recommended on this evidence: `StepUpSink` (10 to 32 ns, 0 B), the side sinks (up to 74 ns, 0 B), the
pre-error buffer (49 to 153 ns per hold) and the audit CPU path (108 to 400 ns before the disk, against an
fsync measured in milliseconds).

Until C1 is built, an application can get its effect for the HTTP client with configuration alone:

```json
"Serilog": { "MinimumLevel": { "Override": { "System.Net.Http.HttpClient": "Warning" } } }
```

That entry also blocks those events in Diagnostic mode, and `StartupReport` warns about it.

## C1: root cutoff (ADR 0049)

Pending central run. The coordinator measures `OutboundCallBenchmarks` and `FrameworkEventBenchmarks` on .NET 11
with `--job short` after merging, and records before and after here.

Changes to the rows: the default scenario now has the root cutoff, so the old "override at Warning" scenario
(`FrameworkEventBenchmarks.RootOverride`, `OutboundCallBenchmarks.StepUpRootOverride`) would repeat it. Each is
replaced by an override at Verbose (`RootVerbose`, `StepUpRootVerbose`), which replaces the cutoff and so measures
the path before ADR 0049. Before is the `Default` and `StepUp` rows above.

| Row | Before (`Default` / `StepUp` above) | After (`Default` / `StepUp`) | `RootVerbose` / `StepUpRootVerbose` |
|---|---|---|---|
| Hosting "Request starting", Information | 460 ns, 1568 B | pending central run | pending central run |
| Routing "Request matched endpoint", Debug | 163 ns, 352 B | pending central run | pending central run |
| Outbound call, 0 extra headers | 8,008 ns, 25.09 KB | pending central run | pending central run |
| Outbound call, 8 extra headers | 8,343 ns, 26.98 KB | pending central run | pending central run |
| Outbound call with `AlwaysLogOutboundRequestSummary`, 0 / 8 extra headers | 8,904 ns, 28.02 KB / 9,725 ns, 29.91 KB | pending central run | n/a |

## C4: skipped request enrichment

The request middleware collects no fields (headers, addresses, token ids, route values, query string) for a
completion event below Warning that the enrichment gate drops: level below `min(live switch, StepUpLevel, Error)`
(ADR 0026). It still collects them when the completion source is in `AlwaysExportCategories` or the `configure`
hook adds a root sink. `RequestLoggingBenchmarks` gains `ExcludedPath`: the request goes to `/health`, whose
Verbose completion event and summary are dropped, so the row exports nothing.

**Pending central run.** Before is the new `ExcludedPath = True` rows run against the library at `a21c622`, after
is the same rows at the C4 commit, both with `--job short` on .NET 11.

| `RequestLoggingBenchmarks`, `ExcludedPath = True` | Before | After |
|---|---|---|
| Stepped False, 4 headers, summary off | pending | pending |
| Stepped False, 32 headers, summary off | pending | pending |
| Stepped False, 32 headers, summary on | pending | pending |
| Stepped True, 32 headers, summary off | pending | pending |

The `ExcludedPath = False` rows must not change.

## C5: request and summary allocation cuts

Five mechanical cuts, one commit each, so a cut that shows no byte reduction can be reverted alone:

| Cut | Commit | Rows it shows in |
|---|---|---|
| `ExcludedPaths.Contains` loops over the prefixes, with no closure and no `prefix + "/"` string | `cc1e264` | every `RequestLoggingBenchmarks` row (called per request by the completion level, and by the summary when on) |
| `ClientKind.Classify` uses loops instead of LINQ | `ae04ff4` | `RequestSummaryBenchmarks` `AllFields = True`; `RequestLoggingBenchmarks` summary on |
| `OutboundRequestSummaryHandler` calls its inner handler without a closure | without a closure | `4aede24` | `OutboundCallBenchmarks` `StepUpOutboundSummary` |
| The summary and body buffering middleware use the `RequestDelegate` overload of `Use` | overload of `Use` | `303f22f` | `RequestLoggingBenchmarks` summary on |
| `Enrich` no longer sets `RequestPath`, which the message template property overwrites; the redacted path is still computed for route values | for route values | `29dec23` | `RequestLoggingBenchmarks` `Stepped = True` |

**Pending central run.** Before is the rows at `55404ba` (ticket 03 merged), after is the same rows at the C5 commits,
both with `--job short` on .NET 11. A cut whose rows show no fewer bytes is reverted.

| Row | Before | After |
|---|---|---|
| `RequestLoggingBenchmarks`, Stepped False, 32 headers, summary off, normal path | pending | pending |
| `RequestLoggingBenchmarks`, Stepped False, 32 headers, summary on, normal path | pending | pending |
| `RequestLoggingBenchmarks`, Stepped True, 32 headers, summary off, normal path | pending | pending |
| `RequestLoggingBenchmarks`, Stepped True, 32 headers, summary on, normal path | pending | pending |
| `RequestLoggingBenchmarks`, Stepped False, 32 headers, summary off, excluded path | pending | pending |
| `RequestSummaryBenchmarks`, `AllFields = False` | pending | pending |
| `RequestSummaryBenchmarks`, `AllFields = True` | pending | pending |
| `OutboundCallBenchmarks`, `StepUpOutboundSummary`, 0 / 8 extra headers | pending | pending |
