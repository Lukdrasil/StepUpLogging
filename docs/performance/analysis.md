# Analysis

Where the logging and audit paths spend their time, ranked by how many events per second one thread gets
through them, from the numbers in [baseline.md](baseline.md) (commit `0705cdd`, ShortRun, one machine).
Nothing here is a claim a benchmark or a test has not measured, except where a line says **Code** (read
from the source) or **Hypothesis** (not measured, and to be measured before anyone builds on it).

How to read the figures: events per second is `1e9 / Mean(ns)`, for one thread. "Library cost" is a row
minus the plain Serilog row of the same shape (238 ns, 424 B, `PipelineBenchmarks.PlainSerilogToNullSink`).
That baseline has no enrichers at all, so the library cost is an upper bound on what any Serilog
application with enrichers would pay extra. The output sink behind every row only counts events: no
exporter is in these numbers.

## Summary

| # | Hot spot | Events/s (1 thread) | Per event | Verdict |
|---|---|---|---|---|
| 1 | Event dropped below the pre-error level (Debug at Warning) | 1.46 M | 685 ns, 1360 B | The common case, and 2.9x the time and 3.2x the bytes of plain Serilog at the baseline. Fixed for the default configuration by the enrichment gate (ADR 0026): 343 ns, 424 B after, the bytes of plain Serilog ([results-root-gate.md](results-root-gate.md)). |
| 1b | The same with redaction on (5 patterns) | 0.76 M | 1309 ns, 1512 B | Redaction adds 624 ns to an event that is then thrown away. After the gate the row was 659 ns, 496 B ([results-root-gate.md](results-root-gate.md)); with `RedactionEnricher` gated too it is 341 ns, 424 B, the row of the default configuration ([results-redaction.md](results-redaction.md), follow-up 3). |
| 2 | Event held in the pre-error buffer (Information at Warning) | 1.18 M | 844 ns, 1360 B | About 160 ns (23 %) over dropped, inside the range [baseline.md](baseline.md) calls unresolved. The buffer's global lock made 8 threads slower than one; fixed by up to 16 LRU stripes and a ring that grows on demand (ADR 0027): with 4096 traces eight threads hold in 231 ns against 711 ns, and a new trace's first hold allocates 224 B against 1032 B ([results-prebuffer.md](results-prebuffer.md)). |
| 3 | Event exported (Warning at Warning) | 1.47 M | 682 ns, 1360 B | No measurable cost over dropped; the exporter is not in this baseline. |
| 4 | Error flush of a full 100-event buffer | 7.5 M events (hold + flush) | 13.3 us per flush, 824 B | Dominated by the holds; the flush alone is not resolved. |
| 5 | Request through the middleware, 4 / 32 headers | 79 k / 33 k requests | 12.7 us, 6.4 KB / 30.5 us, 15 KB | Per header 0.58 to 0.66 us. After follow-ups 3, 5 and 6: 17.3 us, 10.0 KB at 32 headers (-43 %), 11.6 us, 5.4 KB at 4 headers ([results-final.md](results-final.md)). |
| 5b | The same with `AlwaysLogRequestSummary` | 42 k / 24 k requests | +8.5 to +12 us, +3.46 KB | The summary costs about as much as the request log itself. After follow-up 6 the summary adds 2.80 KB instead of 3.46 KB, and `EmitRequestSummary` with every field halves (1.42 us to 723 ns). |
| 6 | Audit write before the disk | 0.18 M to 0.56 M records | 1.8 to 5.7 us, 1.9 to 3.6 KB, without the consumer's encryptor | Microseconds against an fsync that costs milliseconds (ADR 0020), so not a hot spot; encryption is not measured here. |
| 7 | fsync of an audit record | not measured here | | Run in [results-final.md](results-final.md): 2.16 ms per record with one writer, 336 us with eight; the audit CPU is 0.08 % to 1.7 % of it. |

The order is the order of the triage: volume first. Row 7 is the slowest per event by a large margin but
runs once per audit record, while rows 1 to 3 run once per log call.

## 1. Events dropped below the pre-error level

**Measured (baseline commit, before the gate).** `PipelineBenchmarks.DebugDropped`, default configuration, no activity: 685 ns and 1360 B per
call against 238 ns and 424 B for the plain Serilog logger. The library adds 447 ns and 936 B to a Debug
call that exports nothing and holds nothing. With an `Activity` current: 736 ns, 1432 B. With three
category floors and three deny-list prefixes (the two the benchmark sets plus the default Entity Framework Core
entry, which the configuration binder keeps and appends to, `StepUpLoggingOptions.cs:281`): 673 ns (no measurable change). With five redaction
patterns and `RedactLogEventProperties`: 1309 ns, 1512 B.

The sink's own decision is a small part of it. `StepUpSinkBenchmarks.EmitBelowSwitch` takes 15.7 ns
without category rules and 46.8 ns with the deny-list and floors, 0 B either way (the unit tests
`StepUpSink_DroppedBelowLevelSwitch_DoesNotAllocate` and `..._DroppedWithDenyListAndFloors_DoesNotAllocate`
pin that). So at least 90 % of the 685 ns happens before or beside `StepUpSink.Emit`.

**Code (at the baseline commit, before the gate).** The root logger is `MinimumLevel.Verbose()` (`StepUpLoggingExtensions.cs:267`) so the buffer and
trigger sinks see every event. Serilog therefore builds the event and runs every root enricher
(`ApplyCommonEnrichers`, `StepUpLoggingExtensions.cs:471`: log context, the OpenTelemetry trace and span
ids, `ActivityContextEnricher`, `Application`, `Environment`, `MachineName`, and with patterns the
`PathPropertyRedactionEnricher` and `RedactionEnricher`) and offers it to all five root sinks
(`StepUpLoggingExtensions.cs:336-359`) before `StepUpSink.Emit` drops it. The
measured attribution of the 447 ns and 936 B is the ladder below.

What the enrichers cost individually is measured on a fresh event (`EnricherBenchmarks`, baseline
`NewEvent` 734 ns and 1.77 KB for 4 string properties):

| Enricher | Added time | Added bytes |
|---|---|---|
| `ActivityContextEnricher`, no activity | none measurable | none |
| `ActivityContextEnricher`, in an activity | +146 ns | +0.53 KB (4 properties); about 20 B at 16 |
| `AlwaysExportEnricher`, category listed | +190 ns (noisy, see baseline.md) | +0.51 KB (4 properties); none at 16 |
| `RedactionEnricher`, 5 patterns, no match | +2.6 us (6 strings), +7.9 us (18 strings) | +0.13 KB, +0.32 KB |

The +0.5 KB that adding one property costs at 4 properties and about 20 B at 16 is the size of one resize of the
event's property dictionary, **Hypothesis**: the dictionary Serilog creates is sized for the properties
the event arrived with, and the first property an enricher adds beyond that capacity pays for a resize.
If it holds, the extra 936 B of the pipeline are mostly resizes and property objects, and the way to
shrink them is fewer properties added per event, not faster enrichers. The `Redaction` row of the
pipeline (+624 ns over `Default`, +152 B) is consistent with the measured redaction cost of 5 patterns on
the one non-excluded string property the benchmark event carries, which `RedactShortNoMatch` puts at
352 ns for 5 patterns. The other 270 ns or so (the enricher's property snapshot,
`RedactionEnricher.cs:44`, its lookups, and `PathPropertyRedactionEnricher`) are not separated.

**Attribution (measured).** `DroppedPathBenchmarks` (commit `4a81f58`, [results-root-gate.md](results-root-gate.md))
builds a Serilog logger one stage longer per row, in the order the root runs them, and logs a Debug event
through each. Without an `Activity`, a Verbose logger over a null sink is 243 ns and 424 B and the whole
root pipeline is 657 ns and 1360 B, so the pipeline adds 414 ns and 936 B (the 447 ns and 936 B above were
measured on the host; the bytes agree exactly):

| Stage added | Added time | Added bytes |
|---|---|---|
| `FromLogContext` | +3 ns | 0 |
| Trace id and span id enrichers | +156 ns | +360 B |
| `ActivityContextEnricher` | +16 ns; +30 ns in an activity | 0; +24 B in an activity |
| `Application`, `Environment`, `MachineName` | +176 ns | +576 B |
| `WithExceptionDetails` | +25 ns | 0 |
| The five root sinks together | about +40 ns | 0 |

So the two enricher groups that add properties (trace and span ids, then the three properties) are about
330 of the 414 ns and all 936 B; the root sinks are about 40 ns and allocate nothing. Steps of about 15 ns
or less are inside the noise of a three-iteration run. The bytes arrive at those two groups and not at
`ActivityContextEnricher`, which does not separate a one-off resize of the property dictionary from a
per-property cost, so the **Hypothesis** above stays a hypothesis.

**After the gate.** `PipelineBenchmarks.DebugDropped`, default configuration: 343 ns and 424 B without an
`Activity` (668 ns and 1360 B before) and 362 ns and 424 B with one (909 ns and 1432 B before). The bytes
are those of the plain Serilog logger. The `Redaction` scenario: 659 ns and 496 B (1209 ns, 1512 B before);
`RedactionEnricher` still ran on a dropped event then. It is gated now (follow-up 3): 341 ns and 424 B against
618 ns and 496 B in the run that measured it ([results-redaction.md](results-redaction.md)). A consumer root sink (the `configure`
hook) keeps the enrichers on (a `Serilog:AuditTo` sink did too until 10.1, ADR 0047): `ConsumerRootSink` measures 691 ns and 1360 B, the
cost before the gate. The same Debug call through `Microsoft.Extensions.Logging` (`MelDebugDropped`) is
389 ns and 408 B. The roughly 100 to 130 ns that remain over the plain logger (343 ns against 214.5 ns in
that run's plain row, which has an `Error` of 637 ns, and 243 ns in the ladder's) are not separated by a
row; the ladder puts the five root sinks at about 40 ns of them.

**Deferred: a higher root minimum level.** The gate keeps the root at Verbose, so the event is still built
and offered to the root sinks. Raising the root minimum to the lowest level any consumer wants
(`StepUpLevel`, `DiagnosticLevel` in Diagnostic mode), with `MinimumLevel.Override` entries for
`AlwaysExportCategories`, would let Serilog drop a Debug event before it is built. **Hypothesis:** under
about 20 ns and 0 B for a dropped Debug event; no row measures a logger with a higher root minimum, and the number
is to be measured before anyone builds on it. It changes a published answer: `ILogger.IsEnabled(Debug)`
through `Microsoft.Extensions.Logging` is `true` today because the root is Verbose, and it would become
`false` for the dropped levels, which consumers that guard expensive log arguments with `IsEnabled` would
observe. It also has to settle `Serilog:MinimumLevel:Default`, which the library ignores today. So it needs
a decision before it is built; as an opt-in it would be additive. ADRs: 0015, 0024, 0005, 0021, 0026.

**Done for framework defaults (ADR 0049, 10.3.0).** The narrowed form is built: each framework default not kept
in the pre-error buffer gets a root cutoff, a `MinimumLevel.Override` at its floor that is open to Verbose during
Diagnostic mode, with no new option. A hosting `Information` event costs 26 ns and 120 B instead of 460 ns and
1568 B, and a factory `HttpClient` call 653 ns and 2.55 KB instead of 8,008 ns and 25.09 KB
([results-net11-refresh.md](results-net11-refresh.md), "After the 10.3.0 changes"). `IsEnabled` below `Warning`
is `false` for those categories. Dropping application categories on the root before their events are built stays
deferred, as above.

**Candidates.**

- *Redact only what can leave.* **Done** (follow-up 3), not as first proposed. Redacting at flush time for
  held events would have moved the point where fail-closed redaction (ADR 0001) is applied. Instead
  `RedactionEnricher` runs behind the enrichment gate (ADR 0022 D5 amendment, ADR 0026 D3): an event no sink
  can use is not swept, and every event a sink can use is redacted before it reaches one, as before. A dropped
  Debug event with redaction on is 341 ns and 424 B against 618 ns and 496 B
  ([results-redaction.md](results-redaction.md)). The price is that a root `Serilog:Filter` sees a skipped
  event unredacted (ADR 0026 D5).
- *Do not enrich events no sink will use.* **Done** for the default configuration by the enrichment gate
  (ADR 0026, follow-up 2): 343 ns and 424 B for a dropped Debug event, see
  [results-root-gate.md](results-root-gate.md). Dropping the event before it is built is done for framework
  defaults by the root cutoff (ADR 0049) and deferred for application categories, above.
- *Measure first.* **Done** (follow-up 1): the ladder above.

## 2. Events held in the pre-error buffer

**Measured.** `PipelineBenchmarks.InformationHeld`: 844 ns, 1360 B (same bytes as dropped). The 160 ns gap to
`DebugDropped` is 23 %, under the 25 % that [baseline.md](baseline.md) treats as unresolved, so it is not
attributed to the hold; the `Hold` row below is the measured cost of the hold. `PreErrorBufferSinkBenchmarks.Hold` alone:

| Traces | Threads | Per hold | Holds/s (all threads) | Allocated |
|---|---|---|---|---|
| 1 | 1 | 127 ns | 7.9 M | 0 |
| 1 | 8 | 237 ns | 4.2 M | 0 |
| 4096 | 1 | 468 ns | 2.1 M | 1032 B |
| 4096 | 8 | 772 ns | 1.3 M | 1031 B |

Two findings.

*Eight threads hold slower in aggregate than one (baseline; fixed, see below).* The same events take 772 ns each with eight threads
against 468 ns with one when they are spread over many traces, and 237 ns against 127 ns with one trace
(`Hold` reports wall time per hold, so aggregate throughput falls to 60 % and 54 %). **Code (at the baseline commit):** `BufferEvent`
holds `_lruGate` across the buffer lookup, the LRU move-to-front and the enqueue
(`PreErrorBufferSink.cs:163-173`), and the enqueue takes a second lock inside the buffer (`:75`). The
code comment at `:156-160` and ADR 0011 already name `_lruGate` as the known ceiling, with approximate LRU
as the upgrade path. Only the 4096-trace rows are evidence about `_lruGate`: each hold there goes to a
different buffer, so the buffer's own lock is not contended. In the one-trace rows all eight threads also
queue on that one buffer's lock, which approximate LRU would keep, so that gap is not the `_lruGate`
ceiling. Even the 4096-trace gap is an upper bound, since those holds also allocate about 1 KB in eight
threads at once. It is a worst case: eight threads that do nothing but hold. A held event costs about
844 ns end to end and `Hold` alone is 127 ns, so contention shows only when many cores log held events at
their maximum rate.

*A trace's first held event allocates about 1 KB.* With more traces than the buffer keeps (every hold is
a new trace, and evicts the oldest), `Hold` allocates 1032 B per call, against 0 B when the trace already
has its buffer. **Code:** `Buffer` pre-sizes its queue to the configured capacity
(`new Queue<LogEvent>(_capacity)`, `PreErrorBufferSink.cs:69`, 100 events by default, so an 800 B array
plus its header), **Hypothesis:** that array is most of the 1032 B. A request that holds three events
still pays for a hundred slots.

The zero in the first rows is the same fact the unit test `Hold_RepeatedInOneW3CTrace_DoesNotAllocate`
pins: `GetContextKey` reads `activity.TraceId.ToString()` (`:214`), which does not allocate per hold
(the test measures 0 bytes over 10 000 holds in one trace; the benchmark rows use the `TraceId` property
path and also show 0 B). It is not a cost to remove.

**After the change.** Both candidates below were built (ADR 0027), as striping and not as approximate LRU, and
measured in [results-prebuffer.md](results-prebuffer.md) (`PreErrorBufferSinkBenchmarks`, now with 1, 256 and
4096 traces, and the new `PreErrorBufferGrowthBenchmarks`):

| Traces | Threads | Per hold before | Per hold after | Allocated before / after |
|---|---|---|---|---|
| 1 | 1 | 127.5 ns | 150.0 ns | 0 / 0 |
| 1 | 8 | 227.0 ns | 274.4 ns | 0 / 0 |
| 256 | 1 | 164.3 ns | 185.4 ns | 0 / 0 |
| 256 | 8 | 291.8 ns | 106.2 ns | 0 / 0 |
| 4096 | 1 | 488.5 ns | 386.4 ns | 1032 B / 224 B |
| 4096 | 8 | 710.9 ns | 231.1 ns | 1029 B / 224 B |

Eight threads that spread over many traces are 2.7x (256 traces) and 3.1x (4096 traces) faster per hold
and now beat one thread. The one-trace row (all eight threads on one buffer's lock) does not move, and the
single-thread rows are 13 % to 18 % slower where nothing is evicted, which is inside the noise of the run
and which the code predicts (one more hash of the trace id to pick the stripe; **Hypothesis**, not separated).
Allocated bytes per trace, with 3, 10 and 100 events held in it: 224 B, 464 B and 2104 B against 1.01 KB
before. A trace that fills a 100-slot ring therefore allocates about twice what it did, because the ring
doubles through 4, 8, 16, 32, 64 and 100 slots; the crossover is between 32 and 64 events held (arithmetic
from the array sizes, not measured).

**After the hold-cost change.** The hypothesis above, one more hash of the trace id to pick the stripe, was
acted on: the stripe is now chosen from the last 4 characters of the id and the ring grows 4, 16, then its
capacity (ADR 0027, amended; [results-hold-cost.md](results-hold-cost.md)). The single-thread `Hold` rows fall
by 33 ns, 47 ns and 45 ns (1, 256 and 4096 traces), the six `FillAndFlushOnError` rows by 7 % to 30 % (14.9 to
17.1 us to 11.9 to 14.5 us), and the one-trace, eight-thread `Hold` from 289.6 ns to 241.5 ns. The only time row past the 25 % rule
(-30 %, `FillAndFlushOnError`, 256 contexts, 8 threads) has an `Error` of 35.2 us on a mean of 11.9 us, so no
time row is resolved: the direction is reported and the size is not. The hypothesis is not separated
from run to run drift, but the removed hash is the only change on that path. Allocated bytes per trace with
10, 16, 17 and 100 events held are 376 B, 376 B, 1200 B and 1200 B against 464 B, 464 B, 744 B and 2104 B: a
trace of 17 to 32 events costs more than before (744 B to 1200 B) and a trace of 100 less (2104 B to 1200 B).

**Candidates.**

- *Approximate LRU instead of a global lock* (a timestamp on `Buffer` and a periodic sweep, as ADR 0011
  proposes). **Done** (follow-up 4) as striping instead: one stripe per 64 of `PreErrorMaxContexts`, at most 16 (a cap of 1024 or more gives 16 stripes of at least 64; below 128 there is one stripe and the eviction is exact LRU), each with
  its own lock and its own LRU order (ADR 0027), which keeps exact LRU within a stripe and the property the
  old comment protected, that a concurrent eviction must not orphan an event between the touch and the
  enqueue. The one-trace, eight-thread gap (the buffer's own lock) is untouched. ADRs: 0011, 0023, 0015.
  The cost of choosing the stripe, the hash of the whole trace id, is closed by the hold-cost change above.
- *Size a trace's queue on demand* (grow from small). **Done** (follow-up 7): the ring starts with 4 slots and
  doubles up to the capacity. Measured above: the saving is 4.6x fewer bytes at 3 events held and 2.2x at 10;
  at 100 held the doubling costs 2.0x more. ADR: 0015. The growth shape was then changed to 4, 16, capacity
  (see above): 100 events held cost 1200 B, and 17 to 32 events cost more than the doubling did.

## 3. Events exported

**Measured.** `PipelineBenchmarks.WarningExported`: 682 ns, 1360 B, equal to `DebugDropped` in time and
bytes. `StepUpSinkBenchmarks.EmitExported` is 18.5 ns without category rules and 50.9 ns with, against
15.7 ns and 46.8 ns for a drop. The gap is 3 to 4 ns, but the first pair has an `Error` wider than its
`Mean` and the second differs by 9 %, so by [baseline.md](baseline.md)'s rule no difference between an
export and a drop is resolved: both are tens of nanoseconds, an order of magnitude and no more.
`RequestLoggingBenchmarks` shows the same, to the same order of magnitude: stepped up or not, 6.4 KB and 12.7 to 13.6 us (4 headers, no
summary), 6.4 KB and 29.9 to 30.5 us (32 headers).

So the library's own cost of an export is the cost of every event, not of the export. What a real
exporter adds (OTLP serialisation and batching, console or file formatting) is not in this baseline, and
it is where an exported event will cost more than a dropped one. Follow-up 8 added it: an exported warning
through a file is 18 us and through OTLP 15 to 20 us, 20 to 30 times the 0.68 us of the pipeline
([results-final.md](results-final.md), Exporter).

Stepping up does not make the library slower per event: the pipeline spends the same time on the event
whichever level it ends at. It makes more events reach the exporter, which is a cost the exporter owns.

## 4. Error flush

**Measured.** `FillAndFlushOnError`: 13.3 to 14.3 us and 824 B per cycle in every parameter combination (the
threads and traces parameters do not apply to it, since a cycle is one trace on one thread, so its four
rows are one measurement and their spread is noise). A cycle is 100 holds plus
one Error that flushes them, so 7.5 M events per second through hold and flush together. At 127 ns a hold
the 100 holds are about 12.7 us of the 13.3 us; the flush itself is inside the noise of that estimate and
is **not** resolved by this row. The flush writes the events to the bypass logger one by one on the
thread of the failing request (`PreErrorBufferSink.cs:101-106`), so what that costs with a real exporter
behind it is **not** measured.

**Code.** The 824 B per cycle is the size of a 100-reference array, which fits `_queue.ToArray()` at `:95`.
**Hypothesis**, not measured separately.

No candidate yet: the row does not show a flush cost to remove. Follow-up 8 put a real sink behind it: an
Error that flushes two held events costs 66 us through a file and 64 us through OTLP, 4.4 KB and 9.7 KB, and
the difference from the pipeline row is the sink's ([results-final.md](results-final.md)).

## 5. Request logging

**Measured.** `RequestLoggingBenchmarks`, five redaction patterns configured, a request with a path,
three route values, a query string, a user agent and a forwarded-for header:

| Headers | Summary | Per request | Requests/s | Allocated |
|---|---|---|---|---|
| 4 | off | 12.7 us (error wider than mean) | 79 k | 6.4 KB |
| 4 | on | 23.8 us | 42 k | 9.86 KB |
| 32 | off | 30.5 us (error wider than mean) | 33 k | 15.0 KB |
| 32 | on | 42.4 us | 24 k | 18.5 KB |

Between 4 and 32 headers a request gets 16 to 19 us and 8.6 KB more expensive: 0.58 to 0.66 us and 0.31 KB
per header (the four pairs of rows in the table above).
The request summary adds 8.5 to 12 us and 3.46 KB, whatever the header count and whether stepped up.

**Code.** Per header, the enricher joins the values through a LINQ `Where` and `string.Join`, runs
`Redact` and stores the result in a dictionary (`StepUpLoggingExtensions.cs:725-745`). The per-header
time matches one `Redact` over five patterns of a short value (352 ns in `RedactionPatternBenchmarks`)
plus the join and the dictionary, **Hypothesis** that redaction is over half of it. The summary builds
its event with up to seven chained `ForContext` calls (`StepUpLoggingController.cs:177-207`) and redacts
the query string, path, route values, user agent and forwarded-for in the middleware
(`StepUpLoggingExtensions.cs:618-634`); the benchmark does not separate those.

**Candidates.**

- *Fewer allocations per header:* skip the LINQ and the join for the common single-value header. Ceiling
  unmeasured; the measured fact is 0.31 KB per header. ADR: 0009 (what must be redacted), 0008 for the
  client-address rule it must keep.
- *Build the summary's properties once,* not through a chain of `ForContext`. Ceiling: part of the 8.5 to
  12 us; **unmeasured** which part. ADRs: 0008, 0009.
- Both depend on the cost of `Redact` itself (section 8).

**Done** (follow-up 6): a single-valued header is returned as the value itself instead of through `Where` and
`string.Join`, the header dictionary is sized to the header count, and the summary is built as one `LogEvent`
with its properties bound once instead of a `ForContext` chain. Measured in [results-final.md](results-final.md)
against the parent branch: a request allocates 4.87 KB less at 32 headers (14.85 KB to 9.98 KB) and 0.84 KB
less at 4 (6.23 KB to 5.39 KB); the per-header cost falls from 0.31 KB to 0.16 KB; the summary adds 2.80 KB
instead of 3.46 KB; `EmitRequestSummary` with every optional field goes from 1.48 us, 2.77 KB to 725 ns,
2.00 KB. The request time falls 4 % to 15 %, inside the 25 % rule. A summary with no optional field allocates
88 B more (856 B to 944 B), which is the one regression, with no change in time.

## 6. Audit write before the disk

**Measured.** `AuditBenchmarks`, five redaction patterns, a sink that stores nothing:

| Step | Request | Data entries | Time | Allocated |
|---|---|---|---|---|
| `AuditLogger.AuditAsync` | none | 0 | 495 ns | 176 B |
| `AuditLogger.AuditAsync` | present | 0 / 32 | 2.11 us | 352 B |
| `SerializeForSpool` (payload + envelope JSON) | none | 0 | 1.30 us | 1728 B |
| `SerializeForSpool` | none | 32 | 3.42 us | 3144 B |
| `SerializeForSpool` | present | 0 / 32 | 1.42 us / 3.57 us | 1968 B / 3384 B |

The CPU before the fsync, excluding the consumer's encryptor, is 1.8 us (no request, no data) to 5.7 us
(request, 32 data entries) per record: 176 k to 556 k records per second per thread. Encryption is not in
any of these rows: `SerializeForSpool` puts the plaintext payload in the envelope, while the real sink
calls `IAuditPayloadEncryptor.EncryptAsync` between the two (`EncryptedSpoolAuditSink.cs:37`). What it
costs is the consumer's implementation and is **not** measured here. A request context adds 1.6 us: `ReadRequestContext` runs
`ExtractClientAddresses` and redacts the user agent (`AuditLogger.cs:112-127`), three `Redact` calls over
five patterns, which fits the measured redaction cost; 32 data entries add 2.1 us and 1.4 KB to the
serialisation.

ADR 0020 puts the fsync of one record at "single-digit to tens of milliseconds on ordinary SSDs". That
figure is the ADR's, not a measurement of this baseline (the Disk suite was not run). If it holds, the
CPU above, without encryption, is about a tenth of a percent of a 5 ms fsync and less of a slower one,
and no change to it can matter until the fsync is the smaller part. It says nothing about the encryptor's
share of the write. The Disk suite has since measured the fsync ([results-final.md](results-final.md)): 2.16 ms
per record with one writer and 336 us with eight, so the audit CPU is 0.08 % to 0.26 % of a write and at
most 1.7 % when eight writers overlap their fsyncs.

**Code.** The record is serialised twice: the payload to JSON bytes (`SpoolPayload.cs:28`), which the
encryptor turns into ciphertext, and then the envelope with those bytes as a base64 string
(`SpoolWriter.cs:50`). The envelope format is the contract with the receiving service (ADR 0020,
ADR 0016), so a change to it is a contract change, not an optimisation.

**Candidate.** None: with the Disk baseline in hand (follow-up 8) the audit CPU is under 2 % of a write.

## 7. fsync

Not measured in the baseline. `DurableWriteBenchmarks` (1 and 8 writers), `FullSpoolDropBenchmarks` and
`SpoolDrainBenchmarks` exist (issue #69) and are marked `Disk`. **Measured** in
[results-final.md](results-final.md) on btrfs over an NVMe drive, the default job, `STEPUP_BENCH_SPOOL_ROOT`
under `/home`:

| Benchmark | Writers / batch | Per record |
|---|---|---|
| `DurableWriteBenchmarks.WriteRecords` | 1 | 2.16 ms, 7.48 KB |
| `DurableWriteBenchmarks.WriteRecords` | 8 | 336 us, 7.50 KB |
| `FullSpoolDropBenchmarks.DroppedWrite` | | 2.90 us, 2.95 KB (a full spool refuses without touching the disk) |
| `SpoolDrainBenchmarks.DrainSpool` | 1 / 64 | 15.4 ms / 259 us |

The numbers belong to this volume; run them on the target volume with `STEPUP_BENCH_SPOOL_ROOT` set (see
[README.md](README.md)).

## 8. The cost under everything: `Redact`

Redaction runs per pattern per string, in the pipeline (1b), the request logging (5) and the audit write
(6), so its cost scales every row above. **Measured** (`RedactionPatternBenchmarks`):

| Input | 1 pattern | 5 patterns |
|---|---|---|
| Short value, no match | 68 ns, 0 B | 352 ns, 0 B |
| Header of about 1000 characters, no match | 168 ns, 0 B | 2900 ns, 0 B |
| Path that matches the first pattern | 221 ns, 88 B | 602 ns, 88 B |

The cost is linear in the number of patterns for a short value (about 71 ns per pattern) and worse for
a long one: the four patterns added after the first cost 2.7 us together on a header, about 0.7 us each,
so the cost depends on the pattern as well as on the count (which of the four is the expensive one is
not measured). A value no pattern matches comes back as the same string
(`Redact_ReturnsSameInstance_WhenNoPatternMatches`), and the no-match rows allocate nothing, so the cost
is time, not garbage. ADR 0022 D7 said what a consumer pays "is described rather than measured"; these
are the measured numbers for the sample patterns, and they do not transfer to a consumer's patterns.

**Done** (follow-up 5): `Redact` tests one union of the patterns first and returns the input when the union
cannot match it. It is built only for two or more linear-time patterns with equal options and timeouts and no
`#`, so the output equals the loop's except on a timeout (ADR 0001 amendment); equivalence is pinned by an
oracle test over adversarial and 500 seeded random inputs. Measured in [results-redaction.md](results-redaction.md),
five patterns: a short value that matches none 355 ns to 91 ns (3.9x); a header of about 1000 characters
that matches none unchanged (2748 ns to 2684 ns), because `\b\d{16}\b` costs 2.2 us alone and the union scans with
it; a value that matches about 100 ns slower (575 ns to 679 ns, inside the noise), because the union scan
precedes the loop. Open: why that one pattern is 13 times the others on a long header, and whether a
cheaper form of it exists. ADRs: 0001 (fails closed), 0022 D7, 0009.

## Follow-up tasks, ranked

Rank is the measured ceiling times how often the path runs. Every optimisation task starts by adding the
benchmark row it needs, and states its result against [baseline.md](baseline.md).

1. **Break down the dropped-path cost (benchmark only).** **Done:** `DroppedPathBenchmarks` attributes
   the 447 ns and 936 B of section 1 by stage; results in [results-root-gate.md](results-root-gate.md).
2. **Do not enrich events no sink will use** (section 1). **Done** for the default configuration:
   ADR 0026 gates the root enrichers; a dropped Debug event is 343 ns and 424 B
   ([results-root-gate.md](results-root-gate.md)). ADRs 0005, 0015, 0022 D5 and 0024 D4 carry an amendment
   note. `Serilog:MinimumLevel:Default` stays ignored. Dropping events before they are built is done for
   framework defaults by the root cutoff (ADR 0049) and deferred for application categories (section 1).
3. **Redact only what can leave** (section 1). **Done** by gating `RedactionEnricher` (ADR 0022 D4, D5, D7
   and ADR 0026 D1, D3, D5 amended; ADR 0023 untouched): a dropped Debug event with redaction on is 341 ns and
   424 B against 618 ns and 496 B ([results-redaction.md](results-redaction.md)). Fail-closed redaction still
   applies to every event a sink can use.
4. **`PreErrorBufferSink` without a global lock** (section 2). **Done** with up to 16 LRU stripes (ADR 0027;
   ADR 0011's recorded ceiling and ADR 0023 untouched in their decisions): eight threads over 4096 traces
   hold in 231 ns against 711 ns, over 256 traces in 106 ns against 292 ns
   ([results-prebuffer.md](results-prebuffer.md)). Not removed: eight threads on one trace still queue on
   that buffer's own lock; single-thread holds are about 15 to 20 ns slower (unresolved). The stripe is now
   chosen from the last 4 characters of the id, and the holds measure 33 to 47 ns faster (unresolved)
   ([results-hold-cost.md](results-hold-cost.md)).
5. **Cheaper `Redact`** (section 8). **Done** with a union prefilter (ADR 0001 amended): five patterns on a
   short value that matches none, 355 ns to 91 ns; no change on a long header or a value that matches
   ([results-redaction.md](results-redaction.md)). Request logging allocates 0.17 KB less per request, most
   likely from `RedactionEnricher` no longer copying each event's properties, not from the prefilter.
6. **Request logging allocations** (section 5). **Done:** a single-valued header is not joined, the header
   dictionary is presized, the summary is one event built once. A request allocates 4.87 KB less at 32
   headers and 0.84 KB less at 4; the summary adds 2.80 KB against 3.46 KB; `EmitRequestSummary` with every
   field 1.48 us to 725 ns. The request time falls 4 % to 15 %, unresolved; a summary with no optional field
   allocates 88 B more ([results-final.md](results-final.md)). ADRs 0008, 0009 untouched.
7. **Size a trace's buffer on demand** (section 2). **Done** (ADR 0027, ADR 0015 amended): the first held
   event of a new trace allocates 224 B against 1032 B, and a trace with 3 or 10 events held allocates 224 B
   or 464 B against 1.01 KB; one that fills the default 100-slot ring allocates 2104 B
   ([results-prebuffer.md](results-prebuffer.md)). The ring then grew 4, 16, capacity: 1200 B at 100 events
   held, 376 B at 10 ([results-hold-cost.md](results-hold-cost.md)).
8. **Complete the baseline (benchmark only).** **Done:** the Disk suite is recorded; `ExporterBenchmarks`
   put a rolling file and OTLP to a local collector behind a warning, the Error flush and a stepped-up
   request; `SideSinkBenchmarks` covers `StepUpTriggerSink`, `SummarySink` and `ImmediateSink` (8 to 70 ns,
   0 B) and `RequestSummaryBenchmarks` covers `EmitRequestSummary`. Results in
   [results-final.md](results-final.md).

Not recommended on this evidence: any change to the audit CPU path (section 6), now measured at 0.08 % to
1.7 % of a durable write (2.16 ms with one writer, 336 us per record with eight), or to the spool envelope
(a contract with the receiving service, ADR 0020), and any change to `StepUpSink.Emit` itself, which is
15 to 51 ns and allocation-free by test.
