# Changelog

All notable changes to this project will be documented in this file.

Releases from 1.8.0 onward are recorded here. Entries backfilled from each release tag's
`PackageReleaseNotes` and, where those were not updated per release, from the commits between tags.
Tags before 1.8.0 predate this file.

## [10.4.0] - 2026-12-17

### Changed
- **The options section is named `StepUp`.** `AddStepUpLogging()` binds the options from `StepUp` instead of `SerilogStepUp`, so the environment variables are `StepUp__BaseLevel` and so on, no longer easy to confuse with Serilog's own `Serilog__*`. `SerilogStepUp` is deprecated but still read: when no key is set under `StepUp`, the options come from `SerilogStepUp` and the startup report writes a Warning telling you to rename it. When both sections are set, only `StepUp` is read, whole, and a Warning says `SerilogStepUp` is ignored; the two are never merged key by key, so a list option never mixes entries of both. Validation failures and unknown-key Warnings name the section actually read. A `configSectionName` you pass, `"SerilogStepUp"` included, is read as given, with no fallback and no Warning. See MIGRATION.md.

## [10.3.0] - 2026-12-16

### Changed
- **Behaviour change: `ILogger.IsEnabled` below `Warning` is false for the cut framework categories.** Each framework default that is not kept in the pre-error buffer gets a root cutoff: the root logger drops its events below `Warning` before .NET builds them, because no step-up, buffer or trigger could use them. That covers 11 of the 14 `Recommended` prefixes. CORS, the YARP forwarder and health checks, which are kept in the buffer, are not cut. A `CategoryFloors` or `AlwaysExportCategories` key equal to or above a default's prefix removes its cutoff, and a key below the prefix keeps its own sources uncut. `FrameworkCategoryDefaults` `None`, `Mode` `AlwaysOn` and the `configure` hook of `AddStepUpLogging` cut nothing, so a consumer root sink still sees every event. Diagnostic mode cuts nothing until it ends. A `Serilog:MinimumLevel:Override` entry for the prefix or a parent of it, such as `Microsoft.AspNetCore`, removes the cutoff and every carve-out below the entry, so the entry governs those sources. Nothing exported, held or triggered changes. The startup report names the root cutoffs registered. See MIGRATION.md and ADR 0049.
- **Behaviour change: an `Unhealthy` health check no longer steps up logging.** .NET logs each `Unhealthy` result at `Error` on every probe, so one failing check, such as the encrypted spool check while `dead-letter/` holds a record, stepped the service up on every probe and kept it there. `FrameworkCategoryDefaults` `Recommended` now treats `Microsoft.Extensions.Diagnostics.HealthChecks` as a never-trigger category. Its events are still exported, held and flushed, with no floor. A `CategoryFloors` entry for the prefix does not make it trigger again; `FrameworkCategoryDefaults` `None` does. See ADR 0029.
- **Behaviour change: a host fails at startup when the StepUp pipeline was replaced.** An `AddSerilog(...)` or `UseSerilog(...)` registered after `AddStepUpLogging()` replaces the logging pipeline: no StepUp output, step-up or startup report ran, nothing warned, and the request middleware still wrote completion events through the other logger. `UseStepUpRequestLogging()` now throws an `InvalidOperationException` that names the cause. Hosts without HTTP fail too: `AddStepUpLogging()` registers a hosted service whose start throws the same exception, so a worker or command-line host built with `Host.CreateApplicationBuilder()` stops at `StartAsync`. A host that is built but never started runs no hosted service and is not checked. A host where `AddStepUpLogging()` is the last Serilog registration is not affected. See MIGRATION.md.
- **Behaviour change: `RedactLogEventProperties` redacts nested values.** With the flag on, `RedactionRegexes` also apply to the strings inside a destructured object (`{@user}`), a sequence, a dictionary value and the structured `ExceptionDetail`, which passed unredacted before. Only the branch that holds a match is rebuilt; a value with no match keeps its instance, type and structure, and dictionary keys are not redacted. With the flag off nothing changes. See MIGRATION.md and ADR 0022.
- **Behaviour change: `RedactLogEventProperties` redacts exception text.** With the flag on, `RedactionRegexes` also apply to the message, stack trace and full text of a logged exception, on the gated and the bypass output: `@x` in console and file, and the OTLP `exception.message` and `exception.stacktrace`. An event whose exception holds a match is exported as a copy with a replacement exception, so its OTLP `exception.type` is `Lukdrasil.StepUpLogging.RedactedException` and the original type name stays at the start of the exception text. An event with no match keeps its exception. With the flag off nothing changes. See MIGRATION.md and ADR 0022.
- **Behaviour change: sensitive query parameters are masked by default.** The values of `password`, `passwd`, `pwd`, `secret`, `client_secret`, `token`, `access_token`, `refresh_token`, `id_token`, `api_key`, `apikey`, `code`, `sig`, `signature`, `X-Amz-Signature`, `X-Amz-Credential`, `X-Amz-Security-Token` are written as `[REDACTED]`, name kept, in the completion event `QueryString`, the inbound request summary and the `QueryString` of `Microsoft.AspNetCore.Hosting.Diagnostics` events, with or without `RedactionRegexes`, which still apply afterwards. Names match decoded, ignoring case, and a repeated parameter is masked each time. `SensitiveQueryParameters` replaces the built-in list and `AdditionalSensitiveQueryParameters` extends it; a blank entry fails validation. The startup report names the effective list. See MIGRATION.md.
- One factory `HttpClient` call costs 653 ns and 2.55 KB instead of 8,008 ns and 25.09 KB, the same as with plain Serilog. An ASP.NET Core hosting `Information` event costs 26 ns and 120 B instead of 460 ns and 1568 B.
- With `CaptureScopesOnException` on (the default), a thrown exception records only its execution context, once per context, and reads the `LogContext` from it when an event logs the exception. The throw-site properties on the event are unchanged. The cost per throw falls from 274 B to 136 B, and over 10 async frames from 1907 B to 384 B.
- The request middleware collects no fields for a completion event below `Warning` that no sink can use, such as a request to an excluded path. A `/health` request with 32 headers costs 437 ns and 1.25 KB instead of 4,936 ns and 9.65 KB. Failed requests and exported events keep every field.
- The request middleware, the request summary and the outbound summary allocate less: a request with the summary on 520 B less, an outbound call with the summary on 180 B less. The log output is unchanged.

Measurements: .NET 11, `--job short`, see docs/performance/results-net11-refresh.md, "After the 10.3.0 changes".

### Documentation
- The README is shorter: an overview, getting started, the defaults, security and an index. Request logging, category control, buffering, OpenTelemetry, audit logging, hosting and the options table moved to `docs/`.

### Added
- The first time the pipeline sees a foreign completion event, a request completion event that `UseStepUpRequestLogging()` did not write, the library writes one Warning naming `UseSerilogRequestLogging` and telling you to remove it. The event is exported or dropped as before. A foreign middleware that writes to a static `Log.Logger` the library does not own (`SetStaticLogger` false, the default, and no `RequestLoggingOptions.Logger`) is not seen.
- The startup report writes a Warning for each `Serilog:WriteTo` or `Serilog:AuditTo` entry named `Console` while `EnableConsoleLogging` is `true`, and for each entry named `OpenTelemetry` while `EnableOtlpExporter` is `true`, naming the key and the library output it duplicates: every event it receives is written twice. An entry nested in the `Args:configure` list of another entry, such as a `Console` inside `Async`, is checked too, and the Warning names its full key, for example `Serilog:WriteTo:0:Args:configure:0`. Nothing else changes.

### Fixed
- `RedactionRegexes` apply to the `Uri` of `System.Net.Http.HttpClient.*` events, the outbound request .NET logs, as they apply to the inbound `Path`, with `RedactLogEventProperties` off too. A secret in an outbound path was exported in clear when these events were exported, as in Diagnostic mode or with the `System.Net.Http.HttpClient` floor lowered. .NET already masks the query.
- On .NET 10, an `IHttpClientFactory` header event (EventId 102 and 103) exported the raw value of every header, `Authorization` included, as a structured property, while its message showed `*`. Each header property now takes the value of its line in the masked message, on both target frameworks. Only an app that lowers `System.Net.Http.HttpClient` to `Verbose` exports these events. See ADR 0048.
- `AddStepUpLogging()` called before the app's own `AddOpenTelemetry().UseOtlpExporter()` or `AddOtlpExporter()` no longer stops the host with "Multiple calls to UseOtlpExporter" or "Signal-specific AddOtlpExporter methods and the cross-cutting UseOtlpExporter method". The library no longer calls `UseOtlpExporter()`: it registers the OpenTelemetry SDK with a tracer and a meter provider and adds its OTLP exporter to each when the providers are built, unless the app registers `UseOtlpExporter()` or `AddOtlpExporter()`, in either order. Traces and metrics are exported once per signal. The library's OTel SDK log exporter is gone; logs still go through the Serilog OTLP sink.
- An app's own `UseSerilogRequestLogging(...)` or `services.Configure<RequestLoggingOptions>(...)` no longer changes the completion event of `UseStepUpRequestLogging()`. Serilog.AspNetCore configures the one `IOptions<RequestLoggingOptions>` instance and hands it to every request logging middleware, so the last configuration replaced the library's redacting enricher, level and message template, and the completion event carried the app's unredacted fields instead. The library's middleware now runs on options of its own. A kept `UseSerilogRequestLogging` still writes its own second completion event, unredacted; see MIGRATION.md.
- A `Serilog:WriteTo` File sink without `shared: true` corrupted lines: each entry was built twice, once for the gated and once for the bypass output, and the two instances interleaved their writes to one file. Each entry is now built once and both outputs write to it, as `Serilog:AuditTo` sinks already were, so `shared: true` is no longer needed. Gating is unchanged (ADR 0003).

## [10.2.0] - 2026-12-16

### Changed
- **Behaviour change: factory clients log the values of visible outbound headers.** Since .NET 9 every `IHttpClientFactory` client logs each header value in its header Trace events (EventId 102 and 103) as `*`. The library now sets a default for every client: the values of the visible outbound headers are shown, and every other value stays masked. The built-in list is `User-Agent`, `Accept`, `Content-Type`, `Content-Length`, `traceparent`, `X-Request-Id`, `X-Correlation-Id`, `Request-Id`, `Date`, `Allow`, `Retry-After`, `RateLimit`, `RateLimit-Policy`, `X-RateLimit-Limit`, `X-RateLimit-Remaining`, `X-RateLimit-Reset`, `Server` and `Via`. A client's own `RedactLoggedHeaders` replaces the library default for that client, in either registration order. A sensitive header stays masked on every client, whatever the client sets. The audit client and the OTLP exporter clients keep .NET's mask-everything default. See MIGRATION.md and ADR 0048.
- **Behaviour change: `WWW-Authenticate` is no longer a sensitive header.** It is a response header, so it never had an effect on inbound request logging. Outbound it stays masked unless you list it in `AdditionalVisibleOutboundHeaders`, for example to see why an upstream rejected a token.
- `Set-Cookie`, `Proxy-Authenticate`, `Authentication-Info` and `X-Amz-Security-Token` are sensitive headers. The sensitive headers, including `AdditionalSensitiveHeaders`, apply to outbound header logs too, and so do the client IP headers unless `ClientIpLogging` is `Full`.

### Added
- `VisibleOutboundHeaders` replaces the built-in list of visible outbound headers; `[]` masks every value, as before 10.2.0. `AdditionalVisibleOutboundHeaders` adds headers to the effective list. Names match ignoring case, and blank entries are ignored.
- The startup report writes a Warning for each visible outbound header that is also a sensitive header, because it stays masked.

## [10.1.0] - 2026-12-15

### Changed
- **Behaviour change: `Serilog:AuditTo` sinks sit behind the step-up.** They were attached to the Verbose root and exported every event at every level. They now receive the same events as `Serilog:WriteTo` sinks, and an exception from one goes to `SelfLog` instead of the code that logged. No level or sink declared under `Serilog` or `Logging` can now make the library export more than the `SerilogStepUp` options allow. The one exception left is a `Serilog:Enrich` entry that sets the library's own `IsImmediate` or `IsRequestSummary` marker. See MIGRATION.md and ADR 0047.
- `FrameworkCategoryDefaults` `Recommended` also covers `Microsoft.AspNetCore.Http.Result`, the category of `Results.Ok`, `Results.Json` and the other minimal API results. Their `Information` lines were exported during a step-up and flushed by an error.

### Added
- The startup report writes a Warning for each `Serilog:MinimumLevel:Override` (a level or a `$switch`) above the most verbose of `BaseLevel`, `StepUpLevel` and, in Diagnostic mode, `DiagnosticLevel`, because it hides the category's events from the step-up, the pre-error buffer and the trigger.

### Fixed
- The README no longer says that a `Logging:LogLevel` filter drops `AlwaysExportCategories` events, or that every category steps up.
- A `Serilog:WriteTo` sink whose argument names a switch from `Serilog:LevelSwitches` or `Serilog:FilterSwitches` works; before, the host failed to start.

## [10.0.0] - 2026-12-15

### Changed
- **Breaking: `AuditAsync` throws when a full encrypted spool drops the record.** Both `IAuditLogger<T>.AuditAsync` overloads throw the new `AuditRecordDroppedException`, which carries the record's `EventId`, so an operation without an audit record does not succeed unnoticed. The drop is still logged at Critical and counted on `audit_events_dropped_total` and `audit_spool_rejected_full_total`, not on `audit_write_failures_total`. Set `EncryptedSpoolOptions.FullSpoolBehavior` to `Drop` to keep the 9.x behaviour. Without `AddEncryptedSpoolAuditSink`, a custom sink that returns `AuditWriteResult.Dropped` is not affected; a sink that replaces or wraps the spool's after that call follows `FullSpoolBehavior` too. See MIGRATION.md and ADR 0046.
- Dependencies: OpenTelemetry.Extensions.Hosting and OpenTelemetry.Exporter.OpenTelemetryProtocol 1.22.0, Serilog.Formatting.Compact 3.1.0, Serilog.Sinks.Async 2.2.0, Serilog.Sinks.OpenTelemetry 4.3.1; on `net11.0` also Serilog.AspNetCore 11.0.1 and Microsoft.Extensions.Http.Resilience 11.1.0. On `net10.0` those two stay at 10.0.0 and 10.11.1, so a .NET 10 project keeps the 10.x Microsoft.Extensions packages. A project that references `Microsoft.Extensions.Telemetry.Abstractions` directly at a lower version than the one Microsoft.Extensions.Http.Resilience brings gets restore error NU1605 and should raise that reference.

### Added
- `EncryptedSpoolOptions.FullSpoolBehavior` (`Throw`, `Drop`, default `Throw`).

## [9.3.0] - 2026-12-03

### Changed
- The encrypted spool commits concurrent writes as a group: writes that arrive while an fsync runs share the next one, written to one `{first record}.{count}.grp` file. A write that finds no fsync in flight is written alone to its own `.env` file at once, as before. No `WriteAsync` returns before the fsync that covers its record, and a failed fsync fails every write in its group. The drain delivers, dead-letters and counts each record of a group on its own. On btrfs, 64 concurrent writers wrote 5 KB per record instead of 21 KB and saw a p99 of 2.9 ms instead of 19.4 ms. Spools written by 9.2.0 read unchanged; 9.2.0 cannot read a `.grp` file, so drain the spool before downgrading. See ADR 0020 D1 to D3.

## [9.2.0] - 2026-11-28

### Added
- `ClientIpLoggingOnClientError` (`Off`, `Prefix`, `Full`, default `Full`). A request answered with 400 to 499 logs the client address under the higher of this and `ClientIpLogging`: `ClientIp`, `ForwardedFor` and the four IP headers in `Headers`. Secrets stay redacted and the audit trail is unchanged. Set it to `Off` to keep the 9.1 output. See MIGRATION.md and ADR 0044.
- `RemotePort`, and with `TrustForwardedHeaders` `RemoteIp`, in the request summary (Minimal keys `rport`, `rip`) and the completion event whenever the effective client IP mode is `Full`.
- The startup report names the client error mode.
- `Sid`, the caller token's `sid` claim (else `ClaimTypes.Sid`), in the inbound request summary (Minimal key `sid`) and the completion event, next to `Jti`. See ADR 0045.

### Changed
- `RedactionExemptProperties` defaults to `["Jti", "Sid"]`, so the redaction patterns no longer mask the token id and the session id. A configured list replaces the default; `[""]` restores the 9.1 behaviour. See MIGRATION.md and ADR 0045.
- Dependencies: on `net11.0` Serilog.AspNetCore 11.0.0 and Microsoft.Extensions.Http.Resilience 11.0.1; on `net10.0` Serilog.AspNetCore stays 10.0.0 and Microsoft.Extensions.Http.Resilience moves to 10.11.1, so a .NET 10 project keeps the 10.x Microsoft.Extensions packages. Serilog.Sinks.OpenTelemetry 4.3.0 on both. A project that references `Microsoft.Extensions.Telemetry.Abstractions` directly at a lower version than the one Microsoft.Extensions.Http.Resilience brings gets restore error NU1605 and should raise that reference. The options, the log output and the audit wire format are unchanged.

## [9.1.0] - 2026-11-27

### Added
- `RequestSummaryOnError` (`Keep`, `Omit`, default `Keep`). With `Omit` and `AlwaysLogRequestSummary`, a request that fails (status 400 or above, or an unhandled exception) writes no request summary when its completion event is exported; the completion event carries the summary's fields instead (`ClientKind`, `UserAgent`, `ClientId`, `Route`, and the rest at `RequestSummaryDetail`). When the completion event is not exported, for example a 4xx `Warning` under `BaseLevel` `Error`, the summary is still written. The startup report names the mode. See ADR 0043.

### Fixed
- With `CaptureRequestBody`, a request whose endpoint throws an unhandled exception now has its body captured on the completion event, as a 5xx status already had; the exception's 500 was not on the response when the body was considered.

## [9.0.0] - 2026-11-27

### Changed
- **Breaking: the client address is no longer logged or audited by default.** `ClientIp`, `ForwardedFor` and the audit `SourceIp` are left out, and `X-Forwarded-For`, `Forwarded`, `X-Real-IP` and `X-Original-For` are redacted in the logged `Headers`. Request headers themselves are not changed. Set `ClientIpLogging` and `ClientIpAudit` to `Full` to keep the 8.x output. See MIGRATION.md and ADR 0042.

### Added
- `ClientIpLogging` and `ClientIpAudit` (`Off`, `Prefix`, `Full`, default `Off`). `Prefix` writes the client prefix in CIDR form, /24 for IPv4 and /48 for IPv6 (an IPv4-mapped address as IPv4), masks `ForwardedFor` per entry and leaves out a value that does not parse. The startup report names both modes.

### Fixed
- The XML docs of `EnableActivityInstrumentation` and `ServiceInstanceId` describe what the options do: the flag does not gate the buffer flush activity, and an unset `ServiceInstanceId` adds nothing.

## [8.1.0] - 2026-11-27

### Added
- `CaptureScopesOnException` (default `true`): `false` stops recording scopes on every thrown exception. See ADR 0038.

### Fixed
- **The oldest spooled record age no longer reports a record that was already delivered.** When a rejected batch was redelivered record by record and stalled on a later record, `audit_spool_oldest_age_seconds` and the `OldestRecordMaxAge` health signal kept the age of the batch's first record until the next drain cycle. They now report the record the drain is waiting on. See ADR 0041.
- **An event that logs an exception carries the log scopes open where the exception was thrown.** The request completion event, the `ExceptionHandlerMiddleware` event and a `LogError(ex, ...)` in a `catch` outside the `using` block lost every `BeginScope` and `LogContext` property, because the scope was disposed while the exception unwound. Each first-chance exception now records its scopes and the root pipeline adds them, for the exception and its inner exceptions (every entry of an `AggregateException` included, the deepest throw site first), to the event that logs it; a property the event already has keeps its value. Adapted from Serilog.ThrowContext (MIT).

## [8.0.0] - 2026-11-19

### Changed
- **Breaking: `StepUpLoggingController` is created only by `AddStepUpLogging()`.** Its constructors, `SetSummaryLogger`, the string overload of `EmitRequestSummary` and the `LevelSwitch` property are no longer public. Resolve the controller from the container, read the level from `CurrentLevel` and raise it with `Trigger()`. See MIGRATION.md.
- **Breaking: the activity sources are names, not instances.** `StepUpLoggingExtensions.RequestLoggingActivitySource`, `ControllerActivitySource` and `BufferActivitySource` are replaced by `RequestLoggingActivitySourceName`, `ControllerActivitySourceName` and `BufferActivitySourceName`; pass the name to `AddSource`. The values are unchanged.
- `AddStepUpLogging()` always registers its outbound request summary `IHttpMessageHandlerBuilderFilter`; it adds nothing while `AlwaysLogOutboundRequestSummary` is off.
- Options are read once through the options pipeline (`IOptions<StepUpLoggingOptions>`) by one internal settings object; no option, log output or audit wire format changed.

### Added
- **A stuck audit record gets its own trace (#104).** A spooled record with at least one failed delivery attempt starts a trace on its first failure. Its retry Warnings are logged inside it, text unchanged, and one Information entry closes it when the record is delivered: "Audit record {SpoolFile} was delivered after {FailedAttempts} failed attempts and removed from the spool; {SpooledRecords} records remain spooled." A dead-lettered record's Critical entry closes it instead. Spans come from `Lukdrasil.StepUpLogging.Audit.Delivery` (`StepUpLoggingEncryptedSpoolExtensions.AuditDeliveryActivitySourceName`), which the library does not register. The state is in memory only. A record delivered on the first attempt logs nothing new. See ADR 0037.

### Fixed
- `AlwaysLogOutboundRequestSummary` set through `services.Configure` or a configuration source added after `AddStepUpLogging()` now takes effect; it was read once at registration.
- The `TraceFlags` property is always `0` or `1` (the W3C sampled bit). On .NET 10 and 11 a new root activity also carries the random-trace-id flag, and the property was written as `2` or `3`.

## [7.4.0] - 2026-11-13

### Added
- **The package targets `net10.0` and `net11.0`.** `lib/net10.0` is back, so a .NET 10 project can move from 6.4.1 to 7.4.0 and gets every 7.x change. On `net10.0` the package depends on Microsoft.Extensions.Http.Resilience 10.0.0, as 6.4.1 did; on `net11.0` on 11.0.0. The `buildTransitive` targets now ship framework-neutral under `buildTransitive/`.

### Fixed
- **Traces and metrics are exported when the app registers the OpenTelemetry SDK before `AddStepUpLogging()`.** With `EnableOtlpExporter` on and an SDK registration such as `AddOpenTelemetry().WithTracing(...).WithMetrics(...)` without an exporter, the library skipped its exporter and traces and metrics were silently not exported; logs still arrived through the Serilog OTLP sink. The library now adds an OTLP trace processor and metric reader to the app's tracer and meter providers, configured from the `OTEL_EXPORTER_OTLP_*` variables, unless the app registers `UseOtlpExporter()` or `AddOtlpExporter()` anywhere, before or after `AddStepUpLogging()`. The check runs when the providers are built, so an app exporter registered after `AddStepUpLogging()` is exported once and does not throw. An app whose SDK exports only to a non-OTLP backend while `EnableOtlpExporter` is on now also exports traces and metrics over OTLP; `EnableOtlpExporter` `false` stops that, together with the OTLP log export. Without a prior SDK registration nothing changes.

## [7.3.0] - 2026-11-13

### Added
- The request completion event written by `UseStepUpRequestLogging()` carries `ClientIp`, by the same rule as the request summary: `Connection.RemoteIpAddress`, or the first `X-Forwarded-For` entry with `TrustForwardedHeaders`. Before, only the opt-in request summary (`AlwaysLogRequestSummary`) had the source IP. Left out when the address is unknown.

### Changed
- Test and example dependencies: Microsoft.Testing.Platform.MSBuild 2.5.3, OpenTelemetry.Instrumentation.* 1.21.0, Scalar.AspNetCore 2.21.0. The package's own dependencies are unchanged.

## [7.2.0] - 2026-11-11

### Added
- `WriteStartupSummary` (default `true`): `false` leaves out the startup report's `Information` line with the effective configuration, so a command-line tool does not write it, and export it over OTLP, once per command. The report's Warnings for unknown keys and options with no effect are still written.
- README section "Generic host and command-line tools": one `Activity` per operation for the pre-error buffer, the OTLP exit bound, the new option and a size-limited text File sink through `Serilog:WriteTo`.

### Fixed
- **Disposing the host no longer waits 200 s for an OTLP collector that accepts the connection and never answers.** The Serilog OTLP sink waits at most `OTEL_EXPORTER_OTLP_TIMEOUT` milliseconds (default 10000, per the OpenTelemetry specification) for one export instead of the 100 s `HttpClient` default, once for each of the two loggers that flush at dispose. A collector that answers within the timeout sees no change; an export slower than the timeout now fails, so raise the variable for a slow collector. See docs/adr/0036-otlp-export-timeout.md.

## [7.1.0] - 2026-11-11

### Added
- **Native AOT ready.** The library builds with `IsAotCompatible`. In an application published with `PublishAot`, the `Serilog` section works without `Using` for the library's own sinks and enrichers, and the encrypted spool writes through source-generated JSON with the same wire bytes. Under JIT nothing changes. A config-only sink from another package needs a `Serilog:Using` entry in a native image, the reader roots the formatter and console theme type strings of the library's own assemblies (`CompactJsonFormatter`, `RenderedCompactJsonFormatter`, `JsonFormatter`, the console themes) while a type string from another package must be rooted by the application, and a `Data`, `OldValues` or `NewValues` value must be one of the declared types. See the README section "Native AOT" and docs/adr/0035-native-aot-readiness.md.

## [7.0.0] - 2026-11-11

### Changed
- **The package targets `net11.0` only.** `lib/` and `buildTransitive/` ship for `net11.0`; a project on `net10.0` gets restore error NU1202 and stays on 6.4.1. See MIGRATION.md.
- Dependencies: Microsoft.Extensions.Http.Resilience 11.0.0, OpenTelemetry.Extensions.Hosting and OpenTelemetry.Exporter.OpenTelemetryProtocol 1.21.0. The options, the log output and the audit wire format are unchanged.

## [6.4.1] - 2026-10-21

### Changed
- With `RequestSummaryDetail` `Minimal` the `Text` console line writes short keys: `t=17:13:45.110 l=INF tid=<32 hex> src=MyApp.Orders msg="..." ex="..."` instead of `Timestamp=`, `Level=`, `TraceId=`, `SourceContext=`, `Message=` and `Exception=`; `traceparent=` becomes `tp=`. `SourceContext` is `src` because `sc` is the status code. The default `ConsoleTextProperties` under `Minimal` is `["jti", "mth", "path", "sc", "ms"]`, so the summary fields are written after the message again; a configured list is used as given. `Full` and `Compact` output, JSON console, OTLP and file output are unchanged. See docs/adr/0034-minimal-text-console-short-keys.md.

## [6.4.0] - 2026-10-21

### Added
- `RequestSummaryDetail.Minimal`: the `Compact` fields of the inbound and outbound request summary under short keys (`dir`, `mth`, `path`, `sc`, `ms`, `ck`, `ua`, `rt`, `ab`, `cid`, `ip`, `jti`, `hc`, `host`), the template included, so the rendered message is the same. `IsRequestSummary` keeps its name. `Minimal` with both summaries off is reported as an unused option. See docs/adr/0033-request-summary-minimal-keys.md.

## [6.3.2] - 2026-10-21

### Changed
- `ConsoleTextProperties` defaults to `["Jti", "Method", "Path", "StatusCode", "ElapsedMs"]` instead of `["Jti"]`, so the `Text` console line of a request summary carries its fields as keys: `Message="Outbound GET /v1/items 200 1.9265 ms Unknown MyApp/1.0" Jti=<id> Method=GET Path=/v1/items StatusCode=200 ElapsedMs=1.9265`, filterable by `StatusCode=` or `Path=`. The values stay in `Message` too. Other events that carry these properties, such as ASP.NET Core hosting events, also write them. A configured list still replaces the default. JSON console, OTLP and file output are unchanged.

## [6.3.1] - 2026-10-21

### Changed
- **`Text` console line layout:** every item is written as `Key=value`: `Timestamp=15:54:07.221 Level=ERR TraceId=<32 hex> SourceContext=MyApp.Orders Message="Order 42 failed" Jti=<id>`, instead of `[15:54:07.221 ERR] TraceId=<32 hex> MyApp.Orders: Order 42 failed Jti=<id>`. The line is logfmt: a value that is empty or holds a space, `=`, `"`, `\` or a control character is written in double quotes with `"`, `\`, `\r`, `\n` and `\t` escaped and other control characters as `\u00XX`, so a logged value cannot forge a key. The exception is written last as `Exception="..."` on the same line instead of on the following lines, so a stack trace no longer breaks the line into unparseable lines. A parser of the old layout must change. JSON console, OTLP and file output are unchanged.

## [6.3.0] - 2026-10-21

### Added
- `AdditionalExcludePaths` (default none): paths appended to the effective `ExcludePaths`, matched the same way (case-insensitive, a trailing `*` matches a prefix). When `ExcludePaths` is not configured the built-in defaults (`/healthz`, `/metrics`, `/health`) stay, so `SerilogStepUp__AdditionalExcludePaths__0=/.well-known/*` replaces the four variables that restating the defaults needed. `ExcludePaths` keeps its meaning: a configured list still replaces the defaults. Fixes #90.
- `RequestSummaryDetail` (`Full` | `Compact`, default `Full`) and the `RequestSummaryDetail` enum: which fields the inbound and outbound request summary carries. `Full` keeps every property the summary had before, plus the new ones; `Compact` keeps the template properties and the fields that identify the caller. The validator rejects other values, the startup report shows the mode, and `Compact` with both summaries off is reported as an unused option. Part of #91.
- `ClientKind` on every summary: `HealthProbe`, `Bot`, `Tool`, `Library`, `Browser`, `Unknown` or `None`, from an ordered, case-insensitive substring table over the raw User-Agent. A filtering label, not an identity. Part of #91.
- New inbound fields: `Direction`, `Route`, `Aborted` (only when `true`), `ClientId` (`azp`, else `client_id`, redacted like `Jti`), and in `Full` `Protocol`, `Scheme`, `Host` (redacted), `RequestContentLength`, `ResponseContentLength`, `IsAuthenticated`, `AuthScheme` and `EndpointName`. Part of #91.
- `AlwaysLogOutboundRequestSummary` (default `false`): one summary with `Direction` `Outbound` and `HttpClientName` per call through an `IHttpClientFactory` client, from a handler placed outermost so a retried call is summarized once. A failed call writes `ExceptionType` (in `Full`) without `StatusCode` and is rethrown unchanged. The library's audit client and the OTLP exporter clients are never summarized; `new HttpClient()` is not covered. Part of #91. See docs/adr/0032-request-summary-direction-detail-outbound.md.

### Changed
- **Request summary template:** `Request finished {Method} {Path} {StatusCode} {ElapsedMs}` becomes `{Direction} {Method} {Path} {StatusCode} {ElapsedMs} ms {ClientKind} {UserAgent}`. Queries that match the exact template text must change; existing property names are kept.
- **`UserAgent` is always present** on the summary: `(none)` when the header is missing or blank, instead of leaving the property out.
- The summary's property order is the template properties, then `ClientIp`, `Jti`, `QueryString`, `RouteParameters`, `ForwardedFor`, then `IsRequestSummary`.
- The public `StepUpLoggingController.EmitRequestSummary` follows `RequestSummaryDetail`: with `Compact` it drops `QueryString`, `RouteParameters` and `ForwardedFor`.

## [6.2.0] - 2026-10-20

### Added
- `RedactionExemptProperties` (default empty): property names whose values are never passed through `RedactionRegexes`, matched ordinal and case-sensitive. It applies to the `RedactLogEventProperties` sweep and to `Jti` on the request summary and the request completion event, so with a UUID pattern configured `SerilogStepUp__RedactionExemptProperties__0=Jti` keeps `Jti=onrtac:<uuid>` readable. Request inputs (path, query string, headers, route values, `User-Agent`, `X-Forwarded-For`, body) are always redacted. With the default empty list redaction is unchanged. Part of #87. See docs/adr/0031-redaction-exempt-properties-and-keyed-trace.md.
- `ConsoleTraceFormat` (`TraceId` | `Traceparent`, default `TraceId`) and the `ConsoleTraceFormat` enum: how the `Text` console line writes the trace context. `Traceparent` writes the W3C `traceparent=00-<trace id>-<span id>-<flags>`, so a line can be pasted into a trace lookup; the flags are `00` when the event has no `TraceFlags`, and an event without a span id falls back to `TraceId=`. Part of #87.

### Changed
- **`Text` console line layout:** the trace id is written as `TraceId=<32 hex>` instead of a bare 32-hex token after the level, like every other value on the line. A parser of the old column must strip the `TraceId=` prefix. An event without a trace id still gets no trace token. JSON console, OTLP and file output are unchanged.

## [6.1.0] - 2026-10-18

### Added
- `IAuditRejectionObserver` and `AuditRejection`: register any number of observers as singletons (`services.AddSingleton<IAuditRejectionObserver, X>()`) to be told the status code and the top-level `code` of an `application/problem+json` body (at most 16 KiB, otherwise `null`) of each record the endpoint rejects permanently on its own, after it is dead-lettered. A consumer can refresh its sealing key on `422 sealing.unknown_key`, so the records sealed after the refresh are deliverable; the rejected record stays dead-lettered, since the spool holds sealed bytes only. Each observer is bounded by `DeliveryTimeout`, and a throw or a timeout is logged at Warning without stopping the drain. A rejected batch notifies only for the record rejected alone on redelivery. With an observer registered, the Critical dead-letter line names the problem code. With none registered, the body is not read and nothing changes. Part of #71. See docs/adr/0030-rejection-observer.md.

## [6.0.0] - 2026-10-17

### Added
- A startup report through the library's output, whatever the current level: one `Information` line with the effective mode, levels, step-up duration, outputs (the OTLP endpoint as scheme, host and port only), framework defaults preset and request summary setting; a `Warning` for each key under `SerilogStepUp` that matches no option, such as `OtlpEndpoint`; and a `Warning` for `ConsoleFormat` set with `EnableConsoleLogging` `false` and for `RedactLogEventProperties` with no `RedactionRegexes`.

### Changed
- **`DurationSeconds` defaults to 3 instead of 180.** An error raises the level only for the events logged in the next 3 seconds, and each further error restarts it. The failing request's own earlier events still come from the pre-error buffer, but requests after the error no longer export `Information` for three minutes. Set `DurationSeconds` to `180` to keep the previous window. See MIGRATION.md.
- **OTLP export is on only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set.** `EnableOtlpExporter` now defaults to whether the variable is set, so an app without a collector needs no setting to turn it off, and the OpenTelemetry SDK exporter is not registered for it. An app that relied on the default `http://localhost:4317` without the variable, such as one with a collector sidecar, must set `EnableOtlpExporter` to `true` or set the variable. See MIGRATION.md.
- Options validation names each failing key and the value it got, one message per failure, instead of one fixed message listing every rule. Each `RedactionRegexes` entry is checked at startup, so an invalid pattern stops the host with its key named instead of failing when the logger is built.
- A configured `NeverStepUpCategories` list replaces the default entry instead of being appended to it, and `[]` in appsettings now clears it. The property is `string[]?` and is `null` inside the `configureOptions` callback unless configuration sets it; the default applies after the callback, as for `ExcludePaths`. With `FrameworkCategoryDefaults` `Recommended` the EF command category is already floored at `Warning`, so this changes the export only with `None` or a `BaseLevel` above `Warning`.
- The README starts with getting started: install, register, what each deployment must set and what is on by default. A second section lists the options that change the defaults and what each change means in production.

## [5.4.0] - 2026-10-17

### Added
- `FrameworkCategoryDefaults` (`Recommended` | `None`, default `Recommended`) and the `FrameworkCategoryPreset` enum. See Changed.
- `ConsoleFormat` (`Json` | `Text`, default `Json`) and the `ConsoleLogFormat` enum. `Text` writes the console as one readable line per event, `[HH:mm:ss.fff LVL] TraceId SourceContext: message`, with an exception on the following lines. `ConsoleTextProperties` (default `["Jti"]`, a configured list replaces it) lists the properties written after the message as `Name=value` when the event has them, so identity such as the request summary's `Jti` stays on the console without OTLP; other properties not in the message are not written. Line breaks in the message and the values are written as `\r` and `\n`, so a logged value cannot forge a console line; the trace id and `SourceContext` are left out when an event has none. The OTLP exporter and the file sink are unchanged and stay structured. `Json` keeps the previous CompactJSON output.

### Changed
- Framework categories are quiet by default. With `FrameworkCategoryDefaults` `Recommended`, `Microsoft.AspNetCore.Hosting.Diagnostics`, `Microsoft.AspNetCore.Routing`, `Microsoft.AspNetCore.Mvc`, `Microsoft.AspNetCore.Http.HttpResults`, `Microsoft.AspNetCore.StaticFiles`, `System.Net.Http.HttpClient`, `Polly`, `Microsoft.EntityFrameworkCore.Database.Command`, `Microsoft.EntityFrameworkCore.Infrastructure` and `Npgsql.Command` export at `Warning` and above, and their events below `Warning` are no longer held in the pre-error buffer, so an `Error` does not flush them. `Microsoft.AspNetCore.Cors` and `Yarp.ReverseProxy.Forwarder` also export at `Warning` but are still flushed on an error. A failing request now exports the application's events and the request summary instead of the framework's request, endpoint, HTTP client and SQL progress lines, and a step-up window no longer exports framework `Information` for every request. A `CategoryFloors` entry overrides the defaults for every category it matches, even when a default prefix is longer; `None` restores the previous behaviour; `AlwaysOn` does not apply the defaults and Diagnostic mode lifts them unless a `DiagnosticExemptCategories` entry, which may now name a default prefix, keeps them. Consumers with `BaseLevel` `Information` lose these framework `Information` lines from normal export too. The EF Core SQL before an error is no longer flushed by default (amends ADR 0021 D1). The lookup adds about 12 ns per event whose category no user floor matches, with no allocation. See docs/adr/0029-framework-category-defaults.md.
- The request summary middleware allocates less: the `User-Agent` and `X-Forwarded-For` headers are read without boxing, and the first forwarded entry is cut without splitting the header. `ExtractUserAgent` drops from 24 B to 0 B and `ExtractClientAddresses` from 152 B to 48 B on the benchmark machine. `TraceFlags` uses cached properties for the flags 0 and 1.
- `StepUpSink` skips the category floor lookup for `Warning` and above, since no floor passes `Warning`: an exported `Warning` with the framework defaults drops from 40 ns to 17 ns on the benchmark machine. The pre-error buffer no longer re-checks the request summary and immediate markers that `StepUpSink` already refuses: a single-trace hold drops from 52 ns to 44 ns.

### Fixed
- `EnableOtlpExporter = false` set in code (the `AddStepUpLogging(opts => ...)` callback) now also skips registering the OpenTelemetry SDK OTLP exporter. Before, only the appsettings value was read for that decision, so the SDK exporter was registered anyway.
- An OpenTelemetry SDK registered before `AddStepUpLogging` is detected again with OpenTelemetry 1.15, which moved its hosted service to another namespace, so the library no longer adds a second `UseOtlpExporter` registration to the app's own setup.
- `BaseLevel`, `StepUpLevel`, `RequestSummaryLevel`, `DiagnosticLevel` and `CategoryFloors` values must be level names. A number such as `"1"` or `"99"`, or a list such as `"Debug,Error"`, now fails options validation on start.
- The README and examples no longer use options that do not exist (`OtlpEndpoint`, `OtlpProtocol`, `OtlpHeaders`, `OtlpResourceAttributes`, the `LoggerConfiguration.UseStepUpLogging` method, the `APP_VERSION` variable). The README now lists `AlwaysLogRequestSummary`, `RequestSummaryLevel`, `StructuredExceptionDetails` and `ServiceInstanceId`, says where `UseStepUpRequestLogging` goes in the middleware order, and lists settings that have no effect. ADR 0021 no longer says `[]` in appsettings clears `NeverStepUpCategories`.
- `Mode`, `FrameworkCategoryDefaults` and `ConsoleFormat` set to an undefined number, such as `"5"` from appsettings, now fail options validation on start instead of running as an unknown value.
- The README said `"NeverStepUpCategories": []` in appsettings clears the list. The configuration binder binds nothing for an empty array, so the default entry stays; the README now says to clear it in code.

## [5.3.0] - 2026-10-12

### Added
- `PreErrorBufferExcludeCategories` (default `[]`): `SourceContext` prefixes whose events below `Warning` the pre-error buffer never holds, so an `Error` in their trace does not export them. Use it to keep framework categories such as `Microsoft.AspNetCore.Routing`, `Microsoft.AspNetCore.Hosting` or `Polly` at `Warning` in `Auto` mode even when a trace fails. Other categories of the trace still flush, a listed category's `Warning` events are still held and flushed, and an event the switch or a `CategoryFloors` floor lets through is still exported, so Diagnostic mode still exports the listed categories at `DiagnosticLevel`. Matching follows the prefix rule of the other category options, blank entries are ignored, and the default changes nothing. Fixes #79. See docs/adr/0028-prebuffer-exclude-categories.md.

## [5.2.0] - 2026-10-08

### Added
- The `audit_spool_oldest_age_seconds` gauge: age in whole seconds of the oldest record the drain worker is waiting on, 0 for an empty spool. It grows while delivery is stuck behind one record, however empty the spool still is. Fixes #71.
- `EncryptedSpoolOptions.OldestRecordMaxAge` (default none, must be greater than zero when set) and `EncryptedSpoolOptions.OldestRecordStatus` (default `Degraded`): the health check reports the status once the oldest spooled record is older than the maximum. Off unless the maximum is set. Fixes #71.
- `audit_spool_dead_lettered_total` is tagged `reason`: `rejected`, `corrupt` or `unreadable`. Fixes #71.

### Changed
- The delivery contract in the README and ADR 0020 now states how a receiver answers a record that names an unknown key: `503` while keys are not loaded yet (retried), `422` when the key is gone for good (dead-lettered). The status code is the whole contract. Fixes #71.
- The root enrichers (log context, trace and span ids, `Application`, `Environment`, `MachineName`, `ThreadId`, `ProcessId`, `CallStack`, `ServiceVersion`, `ServiceInstanceId`, exception details and the request-path redaction) now run only on events some sink can use: an event at or above `min(live LevelSwitch, StepUpLevel, Error)`, or marked `IsImmediate` or `IsRequestSummary`. A Debug event that is dropped at the default levels no longer pays for them: 424 B instead of 1360 B, 343 ns instead of 668 ns on the benchmark machine. Exported and held events are enriched as before. The gate is off when the `configure` hook is set or `Serilog:AuditTo` has an entry, so a sink on the Verbose root still receives every event enriched. A root `Serilog:Filter` now sees the events below the floor without the library's properties and with an unredacted `RequestPath`; config-declared `Serilog:Enrich` and `Serilog:Properties` are unchanged. The root stays Verbose, so `IsEnabled(Debug)` is unchanged. See docs/adr/0026-root-enrichment-gate.md and docs/performance/results-root-gate.md.
- With `RedactLogEventProperties` on, the property redaction enricher now runs behind the same enrichment gate, so a Debug event that is dropped is no longer swept: 341 ns and 424 B instead of 618 ns and 496 B on the benchmark machine. Exported, held, immediate and summary events are redacted as before, and `StepUpSink` refuses an event the gate skipped, so a skipped event is not exported unredacted, except the one-event race of ADR 0026 D3 (a nested log on the same thread, such as a root filter or a `SelfLog` handler, that fills the slot); the gate is off with the `configure` hook or `Serilog:AuditTo`, and then every event is swept as before. A root `Serilog:Filter` now sees the string properties of a skipped event unredacted. `Redact` tests one union of the patterns first when there are two or more linear-time patterns with the same options and timeout (none containing `#`), and returns the value untouched when the union cannot match it: five patterns on a short value that matches none go from 355 ns to 91 ns. The output is the same as before except on a regex timeout, where a value no pattern matches is no longer replaced by `[REDACTION-ERROR]`. `RedactionEnricher` no longer copies the properties of each event: 80 B to 280 B less per swept event. See docs/adr/0001-fail-closed-redaction.md, docs/adr/0022-application-log-redaction-enricher.md, docs/adr/0026-root-enrichment-gate.md and docs/performance/results-redaction.md.
- The pre-error buffer no longer serialises every held event behind one lock: traces are tracked in up to 16 independent LRU stripes, one per 64 of `PreErrorMaxContexts` (a cap of 1024 or more gives 16 stripes of at least 64 traces each; below 128 there is one stripe holding the whole cap, and the eviction is exactly least recently used), and a trace's buffer starts with 4 slots, grows to 16 and then to `PreErrorBufferSize` instead of being allocated whole. A trace's stripe is chosen from the last 4 characters of its trace id, the same in every process, so the 32-character id is no longer hashed to pick it; a forged `traceparent` can steer traces into one stripe, which then serialises its holds like the old global lock and evicts the honest traces it shares after 64 newer traces instead of about 1024. With many traces, eight threads hold in 231 ns instead of 711 ns, and a new trace's first hold allocates 224 B instead of 1032 B on the benchmark machine; a trace of 3 events allocates 224 B and one of 10 events 376 B, at the default `PreErrorBufferSize` of 100 a trace of 17 or more events allocates 1200 B against 1.01 KB (1032 B) before this change, and the single-thread hold measures 33 to 47 ns faster than the unreleased build before this change, which is inside the benchmark noise (unresolved). With more than one stripe, a full stripe evicts its own least recently used trace, which can be a trace a single global order would have kept. The events a flush exports, their order, and the metric names are unchanged. See ADR 0027 and docs/performance/results-hold-cost.md.
- The request logging allocates less. A request header with a single value is no longer joined through `Where` and `string.Join`, the redacted header dictionary is sized to the header count, and the request summary is built as one event with its properties bound once instead of a `ForContext` chain; the `traceId` parameter of `StepUpLoggingController.EmitRequestSummary` is ignored, as the event takes its trace from `Activity.Current`. On the benchmark machine a request allocates 4.87 KB less with 32 headers (14.85 KB to 9.98 KB) and 0.84 KB less with 4 (6.23 KB to 5.39 KB), the summary adds 2.80 KB instead of 3.46 KB, and `EmitRequestSummary` with every optional field takes 725 ns and 2.00 KB instead of 1.48 us and 2.77 KB. A summary with no optional field allocates 88 B more. The request time falls 4 % to 15 %, inside the benchmark noise. Numbers and the Disk and Exporter benchmarks in `docs/performance/results-final.md`. The summary's `RouteParameters` are converted per value with the summary logger's scalar conversion, not through the logger's collection conversion: a `ToMaximumCollectionCount` below the number of route values, or a destructuring depth limit, on a summary logger you supply through `SetSummaryLogger` or the controller constructor is no longer applied to `RouteParameters`. The library's own bypass logger has no such settings, so the default pipeline is unchanged. See docs/adr/0009-redaction-before-truncation.md.

## [5.1.0] - 2026-10-07

### Added
- `EncryptedSpoolOptions.DeliveryBatchSize` (default 1, 1 to 1024). Above 1 the drain worker posts a run of records as one JSON array to `{EndpointBaseUrl}/audit/batch`, so one receiver round trip delivers many records instead of one; the receiver must implement that endpoint, store a batch whole or reject it whole, and deduplicate on `eventId`. A rejected batch is redelivered record by record to `/audit`, so only the record rejected on its own is dead-lettered. At the default the wire is unchanged. Part of #69. See docs/adr/0020-spool-durability-and-delivery-failures.md.
- `EncryptedSpoolOptions.SpoolFullRecheckInterval` (default 1 s, must be greater than zero): how often a spool found full is measured against the disk again, and the window of the dropped-record log. Part of #69.

### Changed
- Concurrent durable writes no longer queue behind one process-wide gate: a write reserves room in the spool's tally before it writes, so fsyncs overlap and the cap still holds. Part of #69.
- A full spool no longer scans the spool directory on every dropped write: it refuses from the tally and measures the disk again at most once per `SpoolFullRecheckInterval`. Dropped records are logged at Critical at a bounded rate: the first drop of each window by `EventId`, the rest as one summary (count, first and last `EventId`). Every drop is still counted on `audit_spool_rejected_full_total`. Part of #69.
- The drain worker posts the stored bytes unchanged, with a `Content-Length`, instead of re-serializing the envelope and sending it chunked. The body, media type and URI the receiver sees are unchanged. Part of #69.

## [5.0.2] - 2026-09-30

### Fixed
- The #30 fix missed the scope `RequestPath`: ASP.NET Core's hosting log scope attaches the raw request path as `RequestPath` to every event logged during a request, so a secret in the path still leaked through the request summary, the pre-error buffer flush and every application event, and through the `Path` of `Microsoft.AspNetCore.Hosting.Diagnostics` events. `RedactionRegexes` now applies to both on every exported event, whatever `RedactLogEventProperties` is set to. Fixes #66.

## [5.0.1] - 2026-09-30

### Fixed
- The package passed the build assets of `Microsoft.Extensions.Telemetry.Abstractions`, a dependency of `Microsoft.Extensions.Http.Resilience`, to consumers. Its `buildTransitive` props set `DisableMicrosoftExtensionsLoggingSourceGenerator=true`, which replaced the standard `[LoggerMessage]` source generator with `Microsoft.Gen.Logging` in every consuming project. The `Microsoft.Extensions.Http.Resilience` reference is now `PrivateAssets="build;buildtransitive;analyzers;contentfiles"`, and a shipped `buildTransitive` targets file removes every `Microsoft.Extensions.Telemetry.Abstractions` analyzer, `Microsoft.Gen.Logging` and `Microsoft.Gen.Metrics` included, so a consumer uses the standard generator again. A consumer that uses those generators should reference `Microsoft.Extensions.Telemetry.Abstractions` directly to keep them. Fixes #62.

## [5.0.0] - 2026-09-30

BREAKING. See MIGRATION.md for migration steps.

### Changed (breaking)
- `AddStepUpLogging` no longer assigns Serilog's static `Log.Logger`, and disposing the host no longer calls `Log.CloseAndFlush()`. Every host logs through its own DI logger, so the last host built no longer owns `Log.*` calls and disposing one host no longer silences another. Set the new `SetStaticLogger` option (default `false`) to restore the old behavior. `UseStepUpRequestLogging` now writes request completion events to the DI `Serilog.ILogger`. Fixes #31. The "Logging step up..." and "Logging step down..." warnings are now written through the controller's bypass logger instead of the static `Log.Warning`, in both modes, so they no longer pass through the root pipeline (configure-hook sinks, root `Serilog:Filter`/`Enrich`/`Properties`) and the step-down warning now exports even when `BaseLevel` is above Warning. See docs/adr/0025-static-logger-preserved-by-default.md.
- A configured `ExcludePaths` now replaces the built-in defaults (`/healthz`, `/metrics`, `/health`) instead of being appended to them. List the defaults in your configuration to keep them. An explicit `[]` excludes nothing. The defaults apply only when `ExcludePaths` is not configured. Fixes #32.

### Added
- `CategoryFloors` (default `{}`) sets a per-category minimum level: a `SourceContext` prefix exports at `max(switch, floor)`, the most specific matching prefix decides, and an event a floor rejects is held back for the pre-error buffer. `DiagnosticExemptCategories` (default `[]`) names the prefixes that keep their floor during Diagnostic mode. See docs/adr/0024-category-floors-and-diagnostic-mode.md.
- `AlwaysExportCategories` (default empty). Events whose `SourceContext` matches a listed prefix are exported once at any level through the immediate path, so for example `Microsoft.Hosting.Lifetime` startup messages reach the export while `BaseLevel` is Warning. A later error in the same trace does not export them again. Fixes #35. See docs/adr/0024-category-floors-and-diagnostic-mode.md.
- `NeverTriggerCategories` (default `[]`): `SourceContext` prefixes whose `Error`/`Fatal` events do not trigger step-up. The error is still exported and still flushes its trace's pre-error buffer. `sink_error_events_total` now counts only errors that requested a step-up trigger, so errors from these categories are not counted. Fixes #35.
- `Mode = Diagnostic`, entered at startup: the switch sits at `DiagnosticLevel` (default `"Debug"`) for `DiagnosticDurationMinutes` (default 30, 1 to 120), then the controller runs as `Auto`. `Trigger()` is a no-op during the window, start and end Warnings go through the bypass logger, and the new `stepup_diagnostic_active` metric reports the state. Diagnostic lifts the `NeverStepUpCategories` pin: with the default list, EF `Database.Command` SQL (and its parameters when `EnableSensitiveDataLogging` is on) is exported for the whole window, up to 120 minutes. To keep it quiet, add a `CategoryFloors` entry for the category and a `DiagnosticExemptCategories` entry for it. The window is timed by the `TimeProvider` from DI. Fixes #35. See docs/adr/0024-category-floors-and-diagnostic-mode.md.
- `AddStepUpLogging(configureOptions, configure, configSectionName, logFilePath)` overload that takes both the options callback and the `(IServiceProvider, LoggerConfiguration)` callback. The two existing overloads are unchanged. Fixes #35.
- `RedactLogEventProperties` (default `false`). When set, `RedactionRegexes` is also applied to the string-valued and URI-like (`PathString`, `QueryString`, `HostString`, `Uri`, the latter through its decoded `ToString()` form; #34) scalar properties of application log events — not just request metadata — so a secret passed as a message-template argument (e.g. `logger.LogInformation("token={T}", secret)`) is masked too. Opt-in: nothing changes for a consumer who does not set it. Interpolated templates, exception messages, and structured/sequence/dictionary values remain out of scope either way. Fixes #20. See docs/adr/0022-application-log-redaction-enricher.md.

### Fixed
- `RedactionRegexes` did not reach the request path, so a secret carried in the path leaked through the request summary `Path`, the "HTTP ..." event's `RequestPath`, the `LogRequest` span's `http.target` and the route values captured from it. All three now carry the redacted path, and a route value whose text sits inside a redacted part of the path is exported as `[REDACTED]`. `ExcludePaths` still matches the raw path. Fixes #30.
- Pre-error buffering exported an event twice: once at the current level and again when an error in the same trace flushed the buffer, or at shutdown. The buffer now holds only events the step-up gate did not export, so every event is exported at most once. Held-back events are dropped at shutdown instead of exported. Fixes #29. See docs/adr/0023-prebuffer-exactly-once-and-drop-on-dispose.md.
- The encrypted spool's delivery client no longer inherits resilience handlers from `ConfigureHttpClientDefaults`. A consumer's `AddStandardResilienceHandler()` used to retry the audit POST, override `DeliveryTimeout`, and log at Error; `DrainWorker` is now the only retrying layer. A handler you add to the delivery client after `AddEncryptedSpoolAuditSink` still applies. Adds a dependency on `Microsoft.Extensions.Http.Resilience` 10.0.0. Fixes #33. See docs/adr/0020-spool-durability-and-delivery-failures.md.

## [4.0.0] - 2026-08-13

BREAKING. See MIGRATION.md for rationale and migration steps.

### Changed (breaking)
- `AuditEvent.ActorType` is now `required` — it no longer defaults to `"user"`, so every object initializer must set it.
- `Success`/`Failure`/`Denied` take the actor kind as a third positional parameter (`action, actorId, actorType`). The old two-argument factories are gone.
- `AddAuditLogging<TSink>()` now throws when an `IAuditEventSink` is already registered ahead of it (either sink type first), naming the sink being added and, where known, the one already registered.
- `IAuditEventSink.WriteAsync` now returns `ValueTask<AuditWriteResult>` (`Stored` or `Dropped`, no zero member) instead of a bare `ValueTask`. A `Dropped` write is counted on the new `audit_events_dropped_total` counter, skips the companion log, and leaves `audit_events_total` unchanged; an unrecognized result (including `default`, which still compiles) throws `InvalidOperationException` naming the sink.

### Added
- `AuditEvent.OldValues`/`NewValues` (`IReadOnlyDictionary<string, object?>?`, caller-supplied, unredacted — same category as `Data`).
- `AuditEvent.EventId`, owned by the library: a UUIDv7 stamped on every `AuditAsync` call before the record reaches your sink, overwriting any value set through a `with` expression. A retrying or spooling sink can deliver a record more than once; `EventId` is what lets the receiver deduplicate. No source change required, but every record now carries an identifier field your sink did not see before.
- `audit_events_dropped_total` counter under the `StepUpLogging.Audit` meter, joining the existing `audit_events_total`/`audit_write_failures_total`.
- `EncryptedSpoolAuditSink`, registered via `AddEncryptedSpoolAuditSink` — spools audit records to disk write-ahead and drains them to a configured endpoint, encrypting each payload through the `IAuditPayloadEncryptor` port the host implements and supplies. Purely additive: nothing changes for a consumer who does not call it. Fixes #22.

## [3.5.0] - 2026-08-05

Audit logging: the records that answer "who did what, to what, and with what outcome" get a path step-up gating can never drop. Nothing changes for consumers who do not call `AddAuditLogging`. No public API break.

### Added
- `AddAuditLogging<TSink>()`, `IAuditLogger<T>` (`AuditAsync(AuditEvent)`, plus an overload taking a companion log written only after the audit write succeeds), the `AuditEvent` record, and `IAuditEventSink`. Audit writes bypass Serilog entirely and go straight to the sink, so the write is awaited and a sink failure propagates to the business call site instead of vanishing into Serilog's void return (ADR 0016).
- Counters under the `StepUpLogging.Audit` meter: `audit_events_total{outcome}` and `audit_write_failures_total`. Zero events over an observation window is itself the alarm that audit stopped working.

### Notes
- The package ships no `IAuditEventSink` implementation, by design: a default that mirrors to logs or silently swallows records manufactures false confidence in a trail nobody checked. The README carries a database-backed sink to copy. Audit is turned off by not calling `AddAuditLogging`; there is no configuration flag.
- `AddAuditLogging` requires `AddStepUpLogging` — audit resolves the client IP by the same rule as request logging (ADR 0008) rather than adding a second, weaker one. A host missing it refuses to start with a message naming both methods; the two calls are valid in either order. Fixes #19.

## [3.4.0] - 2026-07-27

Request logging no longer reports Error for failures that are not the application's. No public API break.

### Added
- `TreatServerErrorStatusAsError` (default `true`, today's behaviour). Set it to `false` in a reverse proxy or BFF: a request completing with a status code >= 500 but no exception is then logged at Warning instead of Error, so a backend-relayed 5xx no longer triggers step-up or flushes the pre-error buffer. An unhandled exception is still Error either way.

### Fixed
- A client-aborted request (closed tab, reload, dropped connection) was logged at Error, which triggered step-up and flushed the pre-error buffer. On an anonymous route that made log amplification externally controllable — any caller could dump the buffer and open a Debug window on the instance just by disconnecting. Such a request is now logged at Information: still visible at a normal BaseLevel, but no longer a trigger. A genuine exception on an also-aborted request is still Error. Behaviour change without an opt-out (it is the fix); note that a server-initiated cancellation, e.g. an in-flight request at shutdown, is likewise no longer Error. Fixes #17.

## [3.3.0] - 2026-07-23

Fixes from a source review plus one new export behaviour. No public API break.

### Added
- Bypass-routed events — immediate logs (LogImmediate*), request summaries, and pre-error buffer flushes — now also export to config-declared Serilog:WriteTo sinks, not only the built-in OTLP/console/file sinks. Previously, with EnableOtlpExporter false and no console or file sink, these events went nowhere. Behaviour note: a config-declared File sink now attaches to both the gated and bypass loggers, so it must set `shared: true` or it will hit a file lock (ADR 0003). The gated logger still drops immediate/summary events, so there is no double-emit.
- Startup warning (Auto mode) when StepUpLevel is not more verbose than BaseLevel — a likely misconfiguration. Warn, not fail: equal/inverted levels are still accepted and AlwaysOn/Disabled are unaffected (ADR 0007).

### Fixed
- OTLP protocol: the spec-correct OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf was ignored and silently fell back to gRPC. Both `http` and `http/protobuf` now select HttpProtobuf.
- Exclude paths: a wildcard entry like `/api/*` over-matched sibling paths such as `/apifoo`. Matching is now `path == prefix` or `path` starts with `prefix + "/"`, shared by the request-summary middleware and the request-log level filter.
- IsSteppedUp was permanently true when BaseLevel == StepUpLevel (and inverted when the levels were), because state was inferred from a level comparison. It is now tracked by an explicit flag. PerformStepDown is also idempotent, closing a forced-cap + stale-timer double-step-down that drove the active-state counter negative.
- Options validation now rejects non-positive PreErrorBufferSize and PreErrorMaxContexts (previously clamped to 1 silently).
- The step-up trigger sink's background loop survives a throwing Trigger() instead of faulting and permanently disabling step-up.
- Request-body capture uses ReadBlock so a body larger than the reader buffer is captured in full rather than truncated by a short read.
- Pre-error buffer: get-or-create and enqueue are now atomic under the LRU gate, closing a race that could orphan a just-buffered event when a concurrent eviction removed its context.

## [3.2.1] - 2026-07-10

The v3.2.0 tag pointed at a commit whose csproj was still versioned 3.1.0, so no 3.2.0
package was published; 3.2.1 supersedes it.

### Fixed
- Pre-error buffer now floors buffered events at the resolved StepUpLevel, enforced at buffering time. Previously the buffer captured every event (including Verbose/Debug) regardless of configured levels, so an error retroactively exported events below the most detailed level the user opted into. Verbose/Debug events no longer flush on error unless StepUpLevel is set that low; set StepUpLevel to "Verbose" to restore the old firehose behaviour. NeverStepUpCategories remains unaffected — the buffer floor is by level only. Fixes #13. See docs/adr/0015-preerror-buffer-level-floor.md.

## [3.1.0] - 2026-07-10

### Added
- NeverStepUpCategories option: a list of Serilog SourceContext prefixes the step-up never raises above BaseLevel. Defaults to ["Microsoft.EntityFrameworkCore.Database.Command"]. Observable behaviour change: EF Core SQL commands (logged at Information) are no longer exported during the step-up window by default, sparing DB-backed services an SQL flood — and unredacted SQL export — for the duration of every incident. Warning/Error events in listed categories still export (a listed category is pinned to BaseLevel, not silenced); matching is ordinal on an exact or `prefix.`-delimited SourceContext; the list has no effect in AlwaysOn mode; the pre-error buffer is not filtered by it. Set "NeverStepUpCategories": [] to restore 3.0.0 behaviour. No public API break. See docs/adr/0021-never-step-up-categories.md.

## [3.0.0] - 2026-07-10

BREAKING. See MIGRATION.md for rationale and restoration steps.

### Changed (breaking)
- ClientIp no longer trusts X-Forwarded-For by default; it now comes from Connection.RemoteIpAddress. Opt back in with TrustForwardedHeaders: true.
- Request summaries carry a new redacted ForwardedFor property when X-Forwarded-For is present.
- MaxBodyCaptureBytes <= 0 now fails at startup with OptionsValidationException instead of silently disabling body capture.
- Request bodies are now captured for failing (5xx) requests even before step-up engages.
- jti and User-Agent now pass through RedactionRegexes.

### Added
- TrustForwardedHeaders option (default false).
- MaxContinuousStepUpSeconds option (default 0) and StepUpCooldownSeconds option (default 300).

### Fixed
- Request bodies are redacted before truncation, not after.
- Redaction patterns compile with RegexOptions.NonBacktracking.
- OTLP headers and resource attributes are percent-decoded.
- Request summaries are no longer double-exported.
- reloadOnChange is restored for config-declared sinks.
- One ApplyRedaction span per request instead of one per redacted value.

## [2.0.0] - 2026-07-07

BREAKING. See MIGRATION.md.

### Changed (breaking)
- The enableConsoleLogging parameter is removed from both AddStepUpLogging(...) overloads. Console output is now driven solely by StepUpLoggingOptions.EnableConsoleLogging.
- The configure delegate changed from Action<HostBuilderContext, IServiceProvider, LoggerConfiguration> to Action<IServiceProvider, LoggerConfiguration>. The synthesized fake HostBuilderContext (with null Configuration/HostingEnvironment) is gone, removing an NRE risk — resolve IConfiguration/IHostEnvironment from the IServiceProvider instead.
- Config-declared Serilog:WriteTo sinks now sit behind the step-up LevelSwitch instead of exporting everything at Verbose from the Verbose root. Use the immediate (IsImmediate) or request-summary (IsRequestSummary) bypass for always-on export.

### Fixed
- Removed the reflective DiagnosticContext registration.
- The bypass logger is disposed on shutdown so its async buffers flush.
- The File sink is shared.

## [1.14.0] - 2026-07-07

Audit fixes. No public API breaking changes.

### Security
- Redaction fails closed: a regex timeout yields [REDACTION-ERROR] instead of leaking the raw value.

### Fixed
- The step-down timer uses a generation counter and a monotonic clock, so a stale callback can no longer step down after a window extension.
- Request body capture works with endpoints that read the body; buffering is enabled before the pipeline runs.
- The request summary is emitted even when the handler throws (status 500).
- PreErrorBuffer LRU eviction is now O(1).
- Invalid level strings and a non-positive DurationSeconds fail fast via ValidateOnStart instead of silently falling back. The DurationSeconds default is a single canonical 180.

### Removed
- Dead CallStackHelper; per-sink meters are now static; the unused Serilog.Expressions dependency is dropped.

## [1.13.1] - 2026-06-21

### Fixed
- AdditionalSensitiveHeaders are now matched case-insensitively. Previously the comparer was lost when copying the built-in header set, so custom sensitive headers were only redacted when their casing exactly matched the incoming request header - leaking secret values otherwise.

## [1.13.0] - 2026-05-28

### Added
- Request log entries include a Jti property when the authenticated identity carries a jti claim, on both the AlwaysLogRequestSummary bypass path and the Serilog request logging enrichment path. EmitRequestSummary gains an optional jti parameter for callers that pass identity context directly.

## [1.12.1] - 2026-05-20

### Fixed
- Immediate log events (LogImmediate* / BeginImmediateScope) were written twice when an error triggered a pre-error buffer flush. PreErrorBufferSink now skips buffering events tagged IsImmediate=true, since ImmediateSink already forwarded them.

## [1.12.0] - 2026-05-20

### Added
- ImmediateLoggerExtensions with LogImmediateInformation, LogImmediateWarning, LogImmediateError, and BeginImmediateScope — extension methods on ILogger that bypass the step-up LevelSwitch and always export.
- ImmediateSink, and a new OpenTelemetry meter StepUpLogging.Immediate tracking immediate-routed events.

### Changed
- The step-up branch was refactored into a dedicated StepUpSink. Both it and ImmediateSink guarantee exactly-once delivery.

## [1.11.0] - 2026-04-30

### Added
- UserAgent and ClientIp fields on request summaries when AlwaysLogRequestSummary is enabled, including proxy-aware IP detection via the X-Forwarded-For header with a graceful fallback to the direct connection IP.

## [1.10.0] - 2026-03-09

### Added
- EnrichWithCallStack option.

## [1.9.0] - 2026-03-07

### Added
- Structured query string and route value logging.

## [1.8.1] - 2026-03-07

### Fixed
- Circular DI deadlock during AddStepUpLogging startup: Serilog.ILogger is no longer resolved while registering StepUpLoggingController.
- IsOpenTelemetryRegistered recognises the hosted service renamed in OpenTelemetry SDK 1.15.0.
- DiagnosticContext DI registration made robust.

## [1.8.0] - 2026-03-06

### Added
- AlwaysLogRequestSummary option to enable a guaranteed per-request Information-level summary.
- SummarySink to forward IsRequestSummary events to a DI-managed summary logger so summaries are exported independently of the step-up level.
- StepUpLoggingController.EmitRequestSummary API to emit structured request summaries (method, path, status code, elapsedMs, traceId).
- Unit and integration tests for the new summary behavior.

### Fixed
- Avoid duplicate unmanaged Serilog logger instances by centralizing the DI-managed summary logger.


*See README.md for configuration examples.*
