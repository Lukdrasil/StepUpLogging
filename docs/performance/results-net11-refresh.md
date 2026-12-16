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

## Improvement candidates, ranked

Ranked by measured size times how often the path runs. A static review of the code since `2271e62` supplied
the candidates; only C1 and C3 are measured here, the rest are **Hypothesis**. C1, C3, C4 and C5 shipped in 10.3.0
and are measured in [After the 10.3.0 changes](#after-the-1030-changes). C2 was dropped, because C1 removes most of
its target events and it would add cost to the held path.

| # | Candidate | Evidence | Behaviour change |
|---|---|---|---|
| C1 | Raise the root for the framework defaults that are not kept in the buffer: a `MinimumLevel.Override` per prefix, bound to a `LoggingLevelSwitch` at the floor that the controller opens to Verbose while Diagnostic mode is active. | Measured: 8.0 us to 0.7 us and 25 KB to 2.6 KB per outbound call; 460 ns to 26 ns per hosting event, 163 ns to 13 ns per routing event. | `ILogger.IsEnabled` below Warning becomes false for those prefixes, which is the true answer outside Diagnostic mode. Needs an ADR: precedence with `CategoryFloors` (a user floor decides first), `AlwaysExportCategories` and `DiagnosticExemptCategories` under those prefixes, `FrameworkCategoryDefaults` off, AlwaysOn mode, and the `StartupReport` warning for overrides. The narrowed form of the deferred "raised root" in [analysis.md](analysis.md). |
| C2 | Let the enrichment gate skip an event whose category verdict drops it and keeps it out of the buffer. | Hypothesis: about 300 ns and 0.9 KB per such event (the enrichment cost in `DroppedPathBenchmarks`). C1 removes most of these events; C2 still covers user floors with `PreErrorBufferExcludeCategories`. | None for exported or held events. |
| C3 | `ThrowContextEnricher`: store only the `ExecutionContext` (it already restores `LogContext`) and skip a site whose context is the same reference as one already recorded. | Measured cost to cut: 292 ns and 274 B per throw. | None intended; replay order unchanged. |
| C4 | Return early from the request-logging enrichment when the completion event will be dropped (excluded paths such as `/health`). | Hypothesis was: most of the 3.8 us and 5.5 KB of a request row, per probe. Measured: 4,936 ns and 9.65 KB to 437 ns and 1.25 KB per `/health` request with 32 headers, see [C4](#c4-skipped-request-enrichment). | A request that steps up mid-flight logs without its fields. |
| C5 | Per-request allocations: redact path, user agent and forwarded-for once per request, loops instead of LINQ in `ClientKind` and `ExcludedPaths`, the `RequestDelegate` overload of `Use`. | Hypothesis was: a few hundred bytes per request, with redaction patterns set. Measured: 520 B less per request with the summary on, 320 B without, see [C5](#c5-request-and-summary-allocation-cuts). The per-request redaction memo was left out. | None. |

Not recommended on this evidence: `StepUpSink` (10 to 32 ns, 0 B), the side sinks (up to 74 ns, 0 B), the
pre-error buffer (49 to 153 ns per hold) and the audit CPU path (108 to 400 ns before the disk, against an
fsync measured in milliseconds).

Before 10.3.0, an application could get the effect of C1 for the HTTP client with configuration alone:

```json
"Serilog": { "MinimumLevel": { "Override": { "System.Net.Http.HttpClient": "Warning" } } }
```

That entry also blocks those events in Diagnostic mode, and `StartupReport` warns about it. From 10.3.0 the root
cutoff does the same and is lifted in Diagnostic mode, so the entry should be removed (MIGRATION.md, v10.3.0).

## After the 10.3.0 changes

The changes C1, C3, C4 and C5 above, re-run one after another on the same machine with no other work running,
`--job short` on .NET 11. Each table says which commit gave its before and after. Where a row did not exist at the
before commit, the benchmark file from the tip was compiled against the library at that commit; no benchmark
change touches the library.

### C1: root cutoff (ADR 0049)

The default scenario now has the root cutoff, so the old "override at Warning" scenarios
(`FrameworkEventBenchmarks.RootOverride`, `OutboundCallBenchmarks.StepUpRootOverride`) would repeat it. Each is
replaced by an override at Verbose (`RootVerbose`, `StepUpRootVerbose`), which replaces the cutoff and so measures
the path before ADR 0049. Before is the `Default` and `StepUp` rows of the first run above; `RootVerbose` is the
same path measured at the tip `b38279c`.

| Row | Before (first run) | `RootVerbose` / `StepUpRootVerbose` (tip) | After (tip) |
|---|---|---|---|
| Hosting "Request starting", Information | 460 ns, 1568 B | 440 ns, 1568 B | 26 ns, 120 B |
| Routing "Request matched endpoint", Debug | 163 ns, 352 B | 149 ns, 352 B | 13 ns, 32 B |
| Outbound call, 0 extra headers | 8,008 ns, 25.09 KB | 7,811 ns, 25.09 KB | 653 ns, 2.55 KB |
| Outbound call, 8 extra headers | 8,343 ns, 26.98 KB | 8,235 ns, 26.98 KB | 712 ns, 2.74 KB |
| Outbound call with `AlwaysLogOutboundRequestSummary`, 0 extra headers | 8,904 ns, 28.02 KB | n/a | 1,438 ns, 5.26 KB |
| Outbound call with `AlwaysLogOutboundRequestSummary`, 8 extra headers | 9,725 ns, 29.91 KB | n/a | 1,500 ns, 5.45 KB |

An outbound call through the library now allocates the same as with plain Serilog (2.55 KB and 2.74 KB, 650 to
683 ns). The summary row also includes the C5 handler cut (180 B).

### C3: leaner throw-site capture

`ThrowContextBenchmarks` gains `ThrowThroughTenAsyncFrames`: one exception thrown in the innermost of 10 async
frames, rethrown by each. Before is `a21c622`, after the tip `b38279c`.

| `CaptureScopesOnException` | Row | Before | After |
|---|---|---|---|
| off | `ThrowAndCatch` | 596 ns, 192 B | 578 ns, 192 B |
| on (the default) | `ThrowAndCatch` | 864 ns, 466 B | 827 ns, 328 B |
| off | `ThrowThroughTenAsyncFrames` | 11,800 ns, 12376 B | 11,810 ns, 12376 B |
| on (the default) | `ThrowThroughTenAsyncFrames` | 13,507 ns, 14283 B | 13,077 ns, 12760 B |

The handler's cost per throw falls from 274 B to 136 B, and over 10 async frames from 1907 B to 384 B. The time
differences are under 25 % and so unresolved.

### C4: skipped request enrichment

The request middleware collects no fields (headers, addresses, token ids, route values, query string) for a
completion event below Warning that the enrichment gate drops: level below `min(live switch, StepUpLevel, Error)`
(ADR 0026). It still collects them when the completion source is in `AlwaysExportCategories` or the `configure`
hook adds a root sink. `RequestLoggingBenchmarks` gains `ExcludedPath`: the request goes to `/health`, whose
Verbose completion event and summary are dropped, so the row exports nothing. Before is `a21c622`, after
`55404ba` (C4 merged).

| `RequestLoggingBenchmarks`, `ExcludedPath = True` | Before | After |
|---|---|---|
| Stepped False, 4 headers, summary off | 2,153 ns, 5.06 KB | 420 ns, 1.25 KB |
| Stepped False, 32 headers, summary off | 4,936 ns, 9.65 KB | 437 ns, 1.25 KB |
| Stepped False, 32 headers, summary on | 4,924 ns, 9.76 KB | 522 ns, 1.36 KB |
| Stepped True, 32 headers, summary off | 4,880 ns, 9.65 KB | 421 ns, 1.25 KB |

The `ExcludedPath = False` rows did not change: 5.52 KB, 8.77 KB, 10.11 KB and 13.35 KB at both commits.

### C5: request and summary allocation cuts

Five mechanical cuts, one commit each. Each was measured at its own commit against the commit before it, so a cut
with no byte reduction could be reverted alone. Every cut reduced the rows it touches, so none was reverted.

| Cut | Commit | Bytes saved |
|---|---|---|
| `ExcludedPaths.Contains` loops over the prefixes, with no closure and no `prefix + "/"` string | `cc1e264` | 20 B per request, 50 B with the summary on |
| `ClientKind.Classify` uses loops instead of LINQ | `ae04ff4` | 90 B per inbound or outbound summary with all fields, 30 B without |
| `OutboundRequestSummaryHandler` calls its inner handler without a closure | `4aede24` | 90 B per outbound call with the summary on |
| The summary and body buffering middleware use the `RequestDelegate` overload of `Use` | `303f22f` | 120 B per request with the summary on, 80 B on an excluded path |
| `Enrich` no longer sets `RequestPath`, which the message template property overwrites; the redacted path is still computed for route values | `29dec23` | 300 B per request on a normal path |

Before is `55404ba` (C4 merged), after the tip `b38279c`.

| Row | Before | After |
|---|---|---|
| `RequestLoggingBenchmarks`, 4 headers, summary off, normal path | 4,013 ns, 5.52 KB | 3,731 ns, 5.20 KB |
| `RequestLoggingBenchmarks`, 4 headers, summary on, normal path | 5,998 ns, 8.77 KB | 5,822 ns, 8.25 KB |
| `RequestLoggingBenchmarks`, 32 headers, summary off, normal path | 6,579 ns, 10.11 KB | 6,476 ns, 9.79 KB |
| `RequestLoggingBenchmarks`, 32 headers, summary on, normal path | 8,938 ns, 13.35 KB | 8,551 ns, 12.84 KB |
| `RequestLoggingBenchmarks`, 32 headers, summary on, excluded path | 522 ns, 1.36 KB | 501 ns, 1.23 KB |
| `RequestSummaryBenchmarks`, `AllFields = False` | 263 ns, 2.05 KB | 270 ns, 2.02 KB |
| `RequestSummaryBenchmarks`, `AllFields = True` | 569 ns, 2.64 KB | 544 ns, 2.55 KB |
| `OutboundCallBenchmarks`, `StepUpOutboundSummary`, 0 / 8 extra headers | 5.44 KB / 5.63 KB | 5.26 KB / 5.45 KB |

The request rows are Stepped False; Stepped True allocates the same. The time differences are under 25 % and so
unresolved. A request with the summary on now allocates 520 B less than at `55404ba`, which takes back most of the
580 B added since October.
