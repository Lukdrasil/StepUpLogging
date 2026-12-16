# Configuration options

Part of the [Lukdrasil.StepUpLogging](../README.md) documentation.

## Configuration Options

All options with type and effect: [CONFIGURATION.md](../CONFIGURATION.md). "If unconfigured" defaults are replaced by a configured list.

| Option | Default | Environment Variable | Description |
|---|---|---|---|
| **Step-Up Behavior** |
| `Mode` | `Auto` | - | `Auto`, `AlwaysOn`, `Disabled`, `Diagnostic` |
| `BaseLevel` | `"Warning"` | - | Normal level |
| `StepUpLevel` | `"Information"` | - | Step-up level |
| `DurationSeconds` | `3` | - | Step-up length (Auto) |
| `MaxContinuousStepUpSeconds` | `0` (disabled) | - | Cap on one continuous step-up, then forced step-down and cooldown. Must be `0` or `>= DurationSeconds` |
| `StepUpCooldownSeconds` | `300` | - | Triggers ignored this long after a forced step-down. Unused without cap |
| `DiagnosticLevel` | `"Debug"` | - | Switch level in Diagnostic mode |
| `DiagnosticDurationMinutes` | `30` | - | Diagnostic length after startup, 1 to 120 minutes |
| `NeverStepUpCategories` | `["Microsoft.EntityFrameworkCore.Database.Command"]` (if unconfigured) | - | `SourceContext` prefixes never raised above `BaseLevel`. `[]` pins nothing |
| `CategoryFloors` | `{}` | - | Prefix to minimum level, export at `max(switch, floor)`, at most `Warning` |
| `FrameworkCategoryDefaults` | `Recommended` | `SerilogStepUp__FrameworkCategoryDefaults` | Built-in `Warning` floors for framework categories no `CategoryFloors` key matches. `None` = off |
| `DiagnosticExemptCategories` | `[]` | - | Floor prefixes kept in Diagnostic mode. Each must match a `CategoryFloors` key or a `Recommended` framework default |
| `AlwaysExportCategories` | `[]` | - | Prefixes exported once, any level, via the immediate path |
| `NeverTriggerCategories` | `[]` | - | Prefixes whose `Error`/`Fatal` never trigger step-up but still export and flush |
| **Pre-Error Buffering** |
| `EnablePreErrorBuffering` | `true` | - | Pre-error buffering |
| `PreErrorBufferSize` | `100` | - | Max events per request, oldest dropped |
| `PreErrorMaxContexts` | `1024` | - | Max concurrent request contexts, oldest evicted |
| `PreErrorBufferExcludeCategories` | `[]` | - | Prefixes whose events below `Warning` are never buffered, so never flushed |
| **OpenTelemetry Instrumentation** |
| `EnableActivityInstrumentation` | `true` | - | Activity creation |
| **OpenTelemetry** |
| `EnableOtlpExporter` | `true` when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, else `false` | - | OTLP log export. `true` without the variable: `http://localhost:4317` |
| (Endpoint/Protocol) | (env only) | `OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_EXPORTER_OTLP_PROTOCOL` | Env vars only |
| **Additional Sinks** |
| `EnableConsoleLogging` | `false` | - | Console output (dev) |
| `ConsoleFormat` | `Json` | `SerilogStepUp__ConsoleFormat` | `Json` (CompactJSON) or `Text` (logfmt) |
| `ConsoleTraceFormat` | `TraceId` | `SerilogStepUp__ConsoleTraceFormat` | `Text` trace token: `TraceId` or `Traceparent` (`traceparent=00-<trace id>-<span id>-<flags>`) |
| `ConsoleTextProperties` | `["Jti", "Method", "Path", "StatusCode", "ElapsedMs"]` (if unconfigured) | - | Written after `Text` message as `Name=value` when present |
| **Enrichers** |
| `EnrichWithExceptionDetails` | `true` | - | Structured exception details |
| `StructuredExceptionDetails` | `true` | - | Second switch for it. Both must be `true` |
| `EnrichWithThreadId` | `false` | - | Thread ID |
| `EnrichWithProcessId` | `false` | - | Process ID |
| `EnrichWithMachineName` | `true` | - | Machine name |
| `EnrichWithCallStack` | `false` | - | Call stack via Serilog.Enrichers.CallStack (https://github.com/hokagedami/serilog-stacktrace-enricher) |
| `EnrichWithEnvironment` | `true` | - | Environment name (Development/Production) |
| `CaptureScopesOnException` | `true` | - | Adds to an exception event the `BeginScope` and `LogContext` scopes open where it (or an inner one) was thrown. Existing properties win |
| **Request Logging** |
| `AlwaysLogRequestSummary` | `false` | - | One summary per request at `RequestSummaryLevel`, whatever the level |
| `RequestSummaryLevel` | `"Information"` | - | Inbound and outbound summary level |
| `RequestSummaryDetail` | `Full` | - | `Full`, `Compact`, `Minimal` (`Compact` fields, short keys): summary fields, same message. See [Request summary](request-logging.md#request-summary) |
| `RequestSummaryOnError` | `Keep` | - | `Omit`: a failed inbound request with an exported completion event gets no summary, the event carries its fields |
| `AlwaysLogOutboundRequestSummary` | `false` | - | One summary per `IHttpClientFactory` call, outermost handler, not for audit and OTLP exporter clients. Read once at registration. See [Outbound request summary](request-logging.md#outbound-request-summary) |
| `CaptureRequestBody` | `false` | - | Capture POST/PUT/PATCH bodies during step-up |
| `MaxBodyCaptureBytes` | `16384` | - | Body capture limit |
| `ExcludePaths` | `["/healthz", "/metrics", "/health"]` (if unconfigured) | - | Paths not logged. `[]` excludes nothing |
| `AdditionalExcludePaths` | `[]` | `SerilogStepUp__AdditionalExcludePaths__0` | Added to `ExcludePaths`, same matching. Defaults kept unless `ExcludePaths` is set |
| `RedactionRegexes` | `[]` | - | Patterns. Always on request metadata and bodies, on app log properties with `RedactLogEventProperties`. See [Security](../README.md#security) |
| `RedactionExemptProperties` | `["Jti", "Sid"]` (if unconfigured) | `SerilogStepUp__RedactionExemptProperties__0` | Property names never redacted |
| `RedactLogEventProperties` | `false` | - | Opt-in: also redact app log property values |
| `AdditionalSensitiveHeaders` | `[]` | - | Extra sensitive headers, masked in request logging and `IHttpClientFactory` header logs |
| `SensitiveQueryParameters` | built-in list (if unconfigured) | `SerilogStepUp__SensitiveQueryParameters__0` | Values masked as `[REDACTED]` in every logged inbound query, even without `RedactionRegexes`. `[]` masks none. See [Sensitive query parameters](request-logging.md#sensitive-query-parameters) |
| `AdditionalSensitiveQueryParameters` | `[]` | `SerilogStepUp__AdditionalSensitiveQueryParameters__0` | Added to `SensitiveQueryParameters`, built-in kept unless that is set |
| `VisibleOutboundHeaders` | built-in list (if unconfigured) | `SerilogStepUp__VisibleOutboundHeaders__0` | Headers whose values `IHttpClientFactory` header logs show, others `*`. `[]` masks all. Sensitive headers stay masked. Visible values skip `RedactionRegexes` unless `RedactLogEventProperties`. Export only at `Verbose`: `"System.Net.Http.HttpClient": "Verbose"` in `CategoryFloors` plus `StepUpLevel` `Verbose`, or `Diagnostic` mode at `DiagnosticLevel` `Verbose`. See [Outbound header values](request-logging.md#outbound-header-values) |
| `AdditionalVisibleOutboundHeaders` | not set | `SerilogStepUp__AdditionalVisibleOutboundHeaders__0` | Added to `VisibleOutboundHeaders`, built-in kept unless that is set |
| `TrustForwardedHeaders` | `false` | - | `true`: `ClientIp` from first `X-Forwarded-For` entry (v2 behavior). Only behind your own proxy with `ForwardedHeadersMiddleware` |
| `ClientIpLogging` | `Off` | `SerilogStepUp__ClientIpLogging` | `Off`, `Prefix` or `Full`: how `ClientIp`, `ForwardedFor` and IP headers are logged. See [IP Address Detection](request-logging.md#ip-address-detection) |
| `ClientIpLoggingOnClientError` | `Full` | `SerilogStepUp__ClientIpLoggingOnClientError` | Same values. Mode for 4xx, if higher than `ClientIpLogging` |
| `ClientIpAudit` | `Off` | `SerilogStepUp__ClientIpAudit` | Same values. Audit `SourceIp` |
| `TreatServerErrorStatusAsError` | `true` | - | `false`: status >= 500 with **no** exception logs at Warning, not Error, so no step-up. For a reverse proxy / BFF relaying backend 5xx. Unhandled exceptions stay Error |
| **Hosting** |
| `SetStaticLogger` | `false` | - | `true`: sets static `Log.Logger`, host dispose calls `Log.CloseAndFlush()` (pre-5.0.0 behavior). Default: `Log.Logger` untouched, log via DI `ILogger<T>`. Read once at registration. See [MIGRATION.md](../MIGRATION.md#migrating-to-v500) |
| `WriteStartupSummary` | `true` | `SerilogStepUp__WriteStartupSummary` | `false`: startup report drops its `Information` config line, keeps Warnings. See [Generic host and command-line tools](hosting.md#generic-host-and-command-line-tools) |
| **Service Identification** |
| `ServiceVersion` | `null` | - | Property on every event, if set |
| `ServiceInstanceId` | `null` | - | Property on every event, if set |

### Categories the step-up never raises (`NeverStepUpCategories`)

A step-up exports every unfloored category at `StepUpLevel`. High-volume ones flood. EF Core logs each SQL command at `Information` under `Microsoft.EntityFrameworkCore.Database.Command`: the first error in a DB service would export all SQL for `DurationSeconds`, a cost spike mid-incident, with raw SQL (parameters too under `EnableSensitiveDataLogging`).

`NeverStepUpCategories` pins `SourceContext` prefixes to `BaseLevel` while the switch is raised. `Warning` and `Error` still export, only extra verbosity is withheld. Ordinal match: equal, or followed by `.` (`…Database.Command` covers `…Database.Command.Internal`, not `…Database.CommandBuilder`). Default: the EF command category only.

- No effect in `StepUpMode.AlwaysOn` (never steps up, and locally you want the SQL).
- `StepUpMode.Diagnostic` lifts the pin for its window (see [Diagnostic mode](category-control.md#diagnostic-mode)).
- The pin gates export only, not the pre-error buffer (on purpose). `FrameworkCategoryDefaults` `Recommended` (default) keeps EF commands out of the buffer anyway (see [Framework category defaults](category-control.md#framework-category-defaults)). With `None`, an error flush carries the preceding SQL, **unredacted** unless `RedactLogEventProperties` is set: SQL text is an event property, not request metadata (see [Security](../README.md#security)). Do not log sensitive values through EF.

Pre-3.1.0 behaviour (step-up raises everything, EF SQL included): empty the list and turn off the framework defaults, which also keep EF SQL at `Warning`:

```json
{ "SerilogStepUp": { "NeverStepUpCategories": [], "FrameworkCategoryDefaults": "None" } }
```
