# Lukdrasil.StepUpLogging

[![NuGet](https://img.shields.io/nuget/v/Lukdrasil.StepUpLogging.svg)](https://www.nuget.org/packages/Lukdrasil.StepUpLogging/)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)

**Dynamic step-up logging for ASP.NET Core with Serilog** - automatically increase log verbosity when errors occur, with minimal performance overhead.

## In short

**The problem.** Verbose logs cost money and bury signal. Quiet logs hide what led to a bug.

**The idea.** Log little while things work, log a lot right after something breaks.

- Normal: only `Warning`, `Error`, `Fatal` leave the app.
- An `Error` happens: for 3 s every category also exports `Information`. Each new error restarts the 3 s.
- The failing request's earlier `Information` events were held in memory, so they are exported with its error. You see what led to it.
- Noisy framework logs (ASP.NET Core, HttpClient, EF Core, Polly) stay at `Warning` even then.
- Secrets are masked before anything leaves: sensitive headers, sensitive query parameters (`password`, `token`, ...), and whatever your `RedactionRegexes` patterns match.
- One startup line tells you what it ended up using. Bad config stops the app with the key named.

**How to use.**

1. `dotnet add package Lukdrasil.StepUpLogging`
2. `builder.AddStepUpLogging();` as the last logging registration.
3. `app.UseStepUpRequestLogging();` right after `builder.Build()`, in web apps.
4. Pick an output: `OTEL_EXPORTER_OTLP_ENDPOINT` for a collector, or `StepUp:EnableConsoleLogging=true` for stdout.
5. Log through `ILogger<T>` as usual. Nothing else changes in your code.

**Do not.**

- Keep `UseSerilog`, `AddSerilog`, `UseSerilogRequestLogging`, a bootstrap logger or another logging provider next to it. They write duplicates and skip the masking. A replaced pipeline stops the host at startup.
- Add a `Console` or `OpenTelemetry` sink under `Serilog:WriteTo`. The library already writes there.
- Put secrets in message templates or dictionary keys. Those are never masked.

Migrating an app that already logs? Give an agent [docs/agents/upgrade-consumer.md](docs/agents/upgrade-consumer.md).

## Features

✅ **Step-up on errors** - `Warning` normally, `Information` for 3 seconds after an `Error`  
✅ **Pre-error buffering** - A failing request's held events export with its error  
✅ **Quiet framework logs** - ASP.NET Core, HttpClient, Polly, EF Core, Npgsql progress lines stay at `Warning`  
✅ **OpenTelemetry-first** - OTLP when a collector is set. Optional console (JSON or one-line text) and file  
✅ **OpenTelemetry Activities and metrics** - Spans and counters for step-up, buffering, request logging  
✅ **Request logging** - Completion events, optional summary and body capture  
✅ **Sensitive data redaction** - Sensitive headers always. Regex on paths, query strings, route values, bodies, optionally app log properties  
✅ **Fails fast on bad configuration** - Invalid values stop the host, key named. Unknown keys warned  
✅ **Audit logging** - Optional encrypted, durable spool  
✅ **.NET 10.0 and .NET 11.0** - One package, `lib/net10.0` and `lib/net11.0`

## Getting started

### 1. Install

```bash
dotnet add package Lukdrasil.StepUpLogging
```

### 2. Register

```csharp
using Lukdrasil.StepUpLogging;

var builder = WebApplication.CreateBuilder(args);
builder.AddStepUpLogging();

var app = builder.Build();
app.UseStepUpRequestLogging();
// UseStaticFiles, UseRouting, authentication, endpoints...
app.Run();
```

`AddStepUpLogging()` swaps the host's logging for Serilog and reads the `StepUp` section.

- Register it after, or instead of, any `UseSerilog` or `AddSerilog`. Last Serilog registration wins.
- If another replaced the StepUp pipeline, `UseStepUpRequestLogging()` throws, as does worker or command-line host startup. Unstarted hosts are not checked.
- The check is a hosted service from `AddStepUpLogging()`. Hosted services registered before `AddStepUpLogging()` start first, on the replaced pipeline, until it throws.
- A stdout bootstrap logger (`CreateBootstrapLogger()`) writes plain text before the host is built, maybe into JSON console output. Remove or redirect it.
- `UseStepUpRequestLogging()`: one completion event per request that reaches it. Place it right after `builder.Build()`, before `UseStaticFiles`, `UseRouting`, authentication and anything reading the body or ending the request early.

[docs/agents/upgrade-consumer.md](docs/agents/upgrade-consumer.md) has an agent remove every other log writer and prove each record is written once, by the library, with no secret in it.

### 3. Set what your deployment needs

Nothing is required. Set per log destination:

| Deployment | Set | Why |
|---|---|---|
| OpenTelemetry collector | `OTEL_EXPORTER_OTLP_ENDPOINT`, and `OTEL_SERVICE_NAME` | Endpoint turns OTLP on, name identifies the app. Aspire sets both. HTTP collector: add `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf`. Auth: `OTEL_EXPORTER_OTLP_HEADERS` |
| Console (container stdout) | `StepUp:EnableConsoleLogging` = `true` | Without a collector no output is on. `ConsoleFormat` = `Text`: one readable line per event, not JSON |
| Behind your own reverse proxy | `StepUp:TrustForwardedHeaders` = `true`, with `ForwardedHeadersMiddleware` | Else `ClientIp` is the proxy's address |
| App is a reverse proxy or BFF | `StepUp:TreatServerErrorStatusAsError` = `false` | A relayed backend 5xx no longer steps up |

Startup writes one line with the result, for example
`StepUp logging: Mode Auto, BaseLevel Warning, StepUpLevel Information for 3 s; outputs OTLP http://collector:4317; framework defaults Recommended; request summary off`.
Check it after the first deploy. `outputs none` means no log leaves the process.

### What you get by default

| Behaviour | Default |
|---|---|
| Normal export | `Warning`, `Error`, `Fatal` from every category |
| On an `Error` or `Fatal` | `Information`+ from every category for 3 s, except [framework categories](docs/category-control.md#framework-category-defaults) (stay `Warning`). Each error restarts the 3 s, no cap |
| Events before an error | Unexported `Information`+ events held in memory (100 per request, 1024 requests). Exported with the request's error, else dropped |
| Framework categories | ASP.NET Core hosting, routing, MVC, HTTP results, static files, HttpClient, Polly, EF Core commands and infrastructure, Npgsql commands: `Warning`+ even when stepped up, never flushed. CORS, YARP forwarder: `Warning`, but flushed. Health check results never trigger a step-up |
| OTLP export | On if `OTEL_EXPORTER_OTLP_ENDPOINT` is set, else off |
| Console and file output, per-request summary, outbound request summary, request body capture | Off |
| Request completion event | One per request: `Information`, 4xx `Warning`, 5xx or unhandled exception `Error`. Normal export rules, so usually only from `Warning` |
| Excluded paths | `/healthz`, `/metrics`, `/health` |
| Redaction | `Authorization`, `Proxy-Authorization`, `Cookie`, `X-API-Key`, `X-Auth-Token`, `X-Access-Token` and other credential headers always. No regex patterns |
| Client IP | Not logged or audited. `ClientIp`, `ForwardedFor`, `SourceIp` omitted. `X-Forwarded-For`, `Forwarded`, `X-Real-IP`, `X-Original-For` masked in logged headers ([Client IP](docs/request-logging.md#ip-address-detection)) |
| Enrichment | `Application`, `Environment`, `MachineName`, trace and span ids, structured exception details |
| Invalid configuration | Host won't start, error names each bad key and value. Unknown `StepUp` keys warned |

### Typical setups

**Production with a collector.** No `StepUp` settings:

```bash
OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4317
OTEL_SERVICE_NAME=orders-api
OTEL_RESOURCE_ATTRIBUTES=deployment.environment=production
```

**Container that logs to stdout only:**

```json
{ "StepUp": { "EnableConsoleLogging": true, "ConsoleFormat": "Text" } }
```

**Local development, everything visible:**

```json
{
  "StepUp": {
    "Mode": "AlwaysOn",
    "StepUpLevel": "Debug",
    "EnableConsoleLogging": true,
    "ConsoleFormat": "Text"
  }
}
```

Put it in `appsettings.Development.json`, so production keeps the defaults.

**Aspire.** Call `AddStepUpLogging()` in `AddServiceDefaults()` after `ConfigureOpenTelemetry()`. No extra `AddSerilog`. With `EnableOtlpExporter` on, the library adds an OTLP exporter to the tracer and meter providers only if the app adds none (`UseOtlpExporter()` or `AddOtlpExporter()`, before or after `AddStepUpLogging()`).

```csharp
public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder)
    where TBuilder : IHostApplicationBuilder
{
    builder.ConfigureOpenTelemetry();
    builder.AddDefaultHealthChecks();
    builder.Services.AddServiceDiscovery();
    builder.AddStepUpLogging();
    return builder;
}
```

## Changing the defaults

### Where options are set

Bound from `StepUp`: `appsettings.json`, `appsettings.{Environment}.json`, environment variables. Env vars join the path with `__` (`StepUp__DurationSeconds=300`, `StepUp__ExcludePaths__0=/health`) and beat JSON. Up to 10.3.0 the section was named `SerilogStepUp`; with no `StepUp` key set, that section is still read and the startup report warns that it is deprecated ([MIGRATION.md](MIGRATION.md)). Code beats configuration:

```csharp
builder.AddStepUpLogging(opts =>
{
    opts.Mode = builder.Environment.IsDevelopment() ? StepUpMode.AlwaysOn : StepUpMode.Auto;
});
```

A second callback extends the Serilog configuration. It stops skipping enrichment of unexported events, so use it only if needed:

```csharp
builder.AddStepUpLogging(
    opts => opts.StepUpLevel = "Debug",
    (services, lc) => lc.Enrich.WithProperty("Region", "eu-west"));
```

Levels are names: `Verbose`, `Debug`, `Information`, `Warning`, `Error`, `Fatal`. A configured list replaces its default. `[]` empties it.

No effect:

- `Logging:LogLevel`: Serilog replaces the `Microsoft.Extensions.Logging` providers and filters. Use `BaseLevel`, `CategoryFloors`, `FrameworkCategoryDefaults`.
- `Serilog:MinimumLevel:Default`: root always runs at `Verbose`, so buffer and trigger see all. `Serilog:MinimumLevel:Override` still applies but can only quiet, dropping events before step-up, buffer and trigger. Startup warns per override hiding exportable events. Prefer `CategoryFloors`. Floors cap at `Warning`, so keep an `Error` or `Fatal` override only where errors must never be logged.
- `OtlpEndpoint` and other OTLP keys under `StepUp`: use the `OTEL_*` environment variables.

### What a change means in production

**Step-up**

| Option | Default | Effect of changing it in production |
|---|---|---|
| `Mode` | `Auto` | `Disabled`: never steps up. `Warning`+ and error flushes only, least volume. `AlwaysOn`: `StepUpLevel` always, ignores framework defaults and `NeverStepUpCategories`. Volume grows with traffic: dev only. `Diagnostic`: `DiagnosticLevel` (`Debug`) for `DiagnosticDurationMinutes` (30, max 120) after each start, then `Auto`. For one deploy while investigating |
| `BaseLevel` | `Warning` | `Information`: every app `Information` event, always. Large steady volume. `Error`: hides warnings until something fails |
| `StepUpLevel` | `Information` | `Debug`: `Debug` from every unfloored category while stepped up, and in the buffer. Much more incident data and buffer memory |
| `DurationSeconds` | `3` | Default covers requests in flight at the error. The failing request's history comes from the buffer. Longer (e.g. `180`) adds `Information` from all requests for that time after an error: full post-incident detail, volume grows with traffic. Sustained failure restarts the window either way |
| `MaxContinuousStepUpSeconds` | `0` (no cap) | Set it (at least `DurationSeconds`) so a sustained failure cannot keep detail on for hours. After the cap, triggers are ignored for `StepUpCooldownSeconds` (`300`) |
| `NeverTriggerCategories` | none | Their errors still export and flush their request, but raise no level for everyone. For a dependency that fails often and loudly |

**Noise control**

| Option | Default | Effect of changing it in production |
|---|---|---|
| `FrameworkCategoryDefaults` | `Recommended` | `None`: framework `Information` lines return (request started/finished, endpoint executing, each HttpClient and SQL call) in every step-up and error flush, usually several per request. Needed by dashboards built on them |
| `CategoryFloors` | none | `"MyApp.Chatty": "Warning"` keeps it at `Warning` even when stepped up. Max floor is `Warning`, so no error hides. A key also overrides the framework default it matches |
| `PreErrorBufferExcludeCategories` | none | Exported live only, never flushed by an error |
| `AlwaysExportCategories` | none | Every level, always. Volume grows with their traffic |

How category options combine: [Category Control](docs/category-control.md#category-control).

**Outputs**

| Option | Default | Effect of changing it in production |
|---|---|---|
| `EnableOtlpExporter` | On when `OTEL_EXPORTER_OTLP_ENDPOINT` is set | `true` without the variable: exports to `http://localhost:4317` (collector sidecar). `false`: no OTLP even with it set |
| `EnableConsoleLogging` | `false` | `true`: every exported event also to stdout. With OTLP on and stdout shipped by the platform, each event is stored twice |
| `ConsoleFormat` | `Json` | `Text`: one readable line per event, keyed trace id. JSON-parsing log processors lose the structured properties. OTLP and file stay structured |
| `ConsoleTraceFormat` | `TraceId` | `Traceparent`: the `Text` trace token as W3C `traceparent=00-<trace id>-<span id>-<flags>` instead of `TraceId=<trace id>`, to paste into a trace lookup |
| `ConsoleTextProperties` | `["Jti", "Method", "Path", "StatusCode", "ElapsedMs"]`, with `RequestSummaryDetail` `Minimal` `["jti", "mth", "path", "sc", "ms"]` | Written after the message in `Text`. Keeps identity and summary fields on the console without OTLP |

File sink: the `logFilePath` parameter of `AddStepUpLogging`. Daily files, 30 kept.

**Requests**

| Option | Default | Effect of changing it in production |
|---|---|---|
| `AlwaysLogRequestSummary` | `false` | `true`: one summary per request at `RequestSummaryLevel`, at any level. An access log, volume equals traffic |
| `AlwaysLogOutboundRequestSummary` | `false` | `true`: one summary per `IHttpClientFactory` call (not the library's audit client or the OTLP exporter). Read once at startup. Volume grows with outgoing calls |
| `RequestSummaryDetail` | `Full` | `Compact` drops `Protocol`, `Scheme`, `Host` (inbound), content lengths, identity, `EndpointName`, `QueryString`, `RouteParameters`, `ForwardedFor` and `ExceptionType` from both summaries. `Minimal`: `Compact` fields under short keys. Rendered message unchanged |
| `RequestSummaryOnError` | `Keep` | `Omit`: a failed request (4xx, 5xx, exception) whose completion event is exported gets the summary fields on that event, no inbound summary. One line, not two |
| `CaptureRequestBody` | `false` | `true`: POST, PUT, PATCH bodies, up to `MaxBodyCaptureBytes` characters (16384), while stepped up or on a 5xx. Bodies may hold personal data: add `RedactionRegexes`. Each body is buffered in memory |
| `ExcludePaths` | `/healthz`, `/metrics`, `/health` | A configured list replaces these. Restate them, or use `AdditionalExcludePaths` |
| `AdditionalExcludePaths` | none | Added to `ExcludePaths` (or its defaults if unset). `StepUp__AdditionalExcludePaths__0=/.well-known/*` adds one path, defaults kept |
| `TrustForwardedHeaders` | `false` | `true`: `ClientIp` from `X-Forwarded-For`. Any client can forge it unless your proxy overwrites it |
| `ClientIpLogging` | `Off` | `Prefix`: client prefix (`203.0.113.0/24`, `2001:db8:1234::/48`). `Full`: address and IP headers unchanged, as in 8.x |
| `ClientIpLoggingOnClientError` | `Full` | Mode for a 400-499 response, if higher than `ClientIpLogging`. `Off` disables it |
| `ClientIpAudit` | `Off` | `Prefix` or `Full`: `SourceIp` on audit events. Independent of `ClientIpLogging` |
| `TreatServerErrorStatusAsError` | `true` | `false`: a 5xx without exception logs at `Warning`, no step-up or flush. Unhandled exceptions stay `Error` |

**Buffer, redaction and enrichment**

| Option | Default | Effect of changing it in production |
|---|---|---|
| `EnablePreErrorBuffering` | `true` | `false`: saves memory, but errors arrive without the events that led to them |
| `PreErrorBufferSize`, `PreErrorMaxContexts` | `100`, `1024` | Memory bound: size × contexts held events. Too small drops the oldest events of a long request, or requests of a busy instance |
| `RedactionRegexes` | none | Applied to request paths, query strings, route values, headers, bodies. CPU cost per request |
| `RedactLogEventProperties` | `false` | `true`: also to string properties of every exported app event. CPU cost per event |
| `RedactionExemptProperties` | `["Jti", "Sid"]` | These names skip the patterns on every event and the request summary. A secret logged under one exports in clear. Paths, query strings, headers, route values, bodies are always redacted |
| `ServiceVersion`, `ServiceInstanceId` | none | Added to every event if set |
| `EnrichWithThreadId`, `EnrichWithProcessId`, `EnrichWithCallStack` | `false` | More properties per event. Call stacks are expensive |
| `CaptureScopesOnException` | `true` | `false`: no scope recording per thrown exception. Exception events lose their throw site's scopes |

All options and defaults: [Configuration Options](docs/configuration-options.md#configuration-options).

### OpenTelemetry environment variables

| Environment variable | Purpose | Default |
|---|---|---|
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Collector endpoint. Setting it turns OTLP on | none (OTLP export off) |
| `OTEL_EXPORTER_OTLP_PROTOCOL` | `grpc` or `http/protobuf` | `grpc` |
| `OTEL_EXPORTER_OTLP_HEADERS` | Headers, `key1=value1,key2=value2` | none |
| `OTEL_EXPORTER_OTLP_TIMEOUT` | Max wait per export, milliseconds | `10000` |
| `OTEL_SERVICE_NAME` | Service name | `unknown_service:<process name>` |
| `OTEL_RESOURCE_ATTRIBUTES` | Resource attributes, `key1=value1,key2=value2` | none |

Keys and values of `OTEL_EXPORTER_OTLP_HEADERS` and `OTEL_RESOURCE_ATTRIBUTES` are **percent-decoded** (OpenTelemetry spec): `Authorization=Basic%20QWxhZGRpbg%3D%3D` arrives as `Basic QWxhZGRpbg==`. A literal comma in a value is impossible.

### Startup report and validation

On logger build the library writes, via its own output, at any level:

- One `Information` line: effective config, incl. client IP modes for logs, client errors, audit. OTLP endpoint as scheme, host, port only. `WriteStartupSummary` `false` omits it, not the Warnings.
- A `Warning` per unknown `StepUp` key (misspelled `BaseLvel`, or `OtlpEndpoint`). Key ignored.
- A `Warning` when the options come from the deprecated `SerilogStepUp` section, or when that section is ignored because `StepUp` is set.
- A `Warning` per no-effect value: `ConsoleFormat` with `EnableConsoleLogging` `false`, `RedactLogEventProperties` without `RedactionRegexes`.
- A `Warning` per `Serilog:MinimumLevel:Override` hiding exportable events ([Where options are set](#where-options-are-set)).
- A `Warning` per visible outbound header that is also sensitive, as it stays masked ([Outbound header values](docs/request-logging.md#outbound-header-values)).
- A `Warning` per `Serilog:WriteTo` or `Serilog:AuditTo` entry `Console` with `EnableConsoleLogging` `true`, or `OpenTelemetry` with `EnableOtlpExporter` `true`, also one nested in another entry's `Args:configure` list (such as `Async`). The library writes there too, so each event doubles. Remove the entry.

An invalid value stops startup with an `OptionsValidationException` naming each bad key and its value, for example
`StepUp:BaseLevel must be a Serilog level name (Verbose, Debug, Information, Warning, Error, Fatal), got 'Warnign'.`

## Documentation

| Topic | Page |
|---|---|
| Every option, type and effect | [CONFIGURATION.md](CONFIGURATION.md) |
| Options table with environment variables | [docs/configuration-options.md](docs/configuration-options.md) |
| Floors, framework defaults, always-export, never-trigger, Diagnostic mode | [docs/category-control.md](docs/category-control.md) |
| Completion event, request summary, client IP, header and query redaction | [docs/request-logging.md](docs/request-logging.md) |
| Pre-error buffer, immediate logging, manual `Trigger()` | [docs/buffering.md](docs/buffering.md) |
| Activities and metrics | [docs/opentelemetry.md](docs/opentelemetry.md) |
| `IAuditLogger<T>`, encrypted spool, delivery contract | [docs/audit-logging.md](docs/audit-logging.md) |
| Workers, command-line tools, Native AOT | [docs/hosting.md](docs/hosting.md) |
| Upgrading between versions | [MIGRATION.md](MIGRATION.md), [CHANGELOG.md](CHANGELOG.md) |
| Migrating an app with an agent | [docs/agents/upgrade-consumer.md](docs/agents/upgrade-consumer.md) |
| Design decisions | [docs/adr](docs/adr) |

## Performance

Benchmark (k6 load test, 50 VUs, 3 minutes):

| Metric | Standard Serilog | StepUpLogging | Improvement |
|--------|------------------|---------------|-------------|
| Avg Latency | 1.19 ms | 0.98 ms | **-18%** ⚡ |
| P95 Latency | 2.12 ms | 1.64 ms | **-23%** ⚡ |
| Throughput | 165.77 req/s | 166.21 req/s | **+0.3%** |

Full [performance test results](tests/k6/performance_test_results.md).

[docs/performance](docs/performance/README.md) has per-component BenchmarkDotNet benchmarks (log pipeline, sinks, enrichers, redaction, request logging, audit CPU, encrypted spool), a baseline and ranked hot spots.

## How It Works

1. **Normal**: logs at `BaseLevel` (e.g. Warning).
2. **Error**: `StepUpTriggerSink` triggers step-up.
3. **Step-up**: logs at `StepUpLevel` (e.g. Information) for the configured duration.
4. **Restore**: back to `BaseLevel` when it expires.

### Export Architecture

**Primary: OpenTelemetry OTLP** (production): OTLP collector (default `localhost:4317`), gRPC or HTTP. Structured, full trace context, resource attributes for service identity.

**Fallback: Console** (development/legacy): `EnableConsoleLogging: true`, for local dev or direct collection. `ConsoleFormat`: `Json` (default, CompactJSON, all properties) or `Text` (one readable line per event). Console only, OTLP and file stay structured.

```text
Timestamp=15:54:07.218 Level=WRN TraceId=c4fed5a2d96d1640c013ae014f5d162d SourceContext=PersonalTokens.DataAccess.KeycloakUserTokenIssuer Message="The PAT user token mint was refused with HTTP 400 and OAuth error invalid_scope: Invalid scopes: audience."
Timestamp=15:54:07.221 Level=ERR TraceId=c4fed5a2d96d1640c013ae014f5d162d SourceContext=Serilog.AspNetCore.RequestLoggingMiddleware Message="HTTP POST /api/pat/exchange responded 502 in 36.1778 ms" Jti=4ebece0627d94b5f9f37c969bb17d27f
```

`Text` is one [logfmt](https://brandur.org/logfmt) line of `Key=value` items: `Timestamp`, `Level`, `TraceId=<trace id>`, `SourceContext`, rendered `Message`, each present `ConsoleTextProperties` entry as `Name=value`, then `Exception` with stack trace. No other properties outside the message template. A value that is empty or holds a space, `=`, `"`, `\` or a control character is double-quoted, `"`, `\`, `\r`, `\n`, `\t` escaped, other control characters as `\u00XX`. Values cannot forge keys or lines, and Loki `| logfmt` or Vector `parse_logfmt` read them as is.

`ConsoleTraceFormat: Traceparent` writes W3C `traceparent=00-c4fed5a2d96d1640c013ae014f5d162d-c692a71cf2b6dbbb-01` instead, to paste into a trace lookup. Flags from `TraceFlags`, else `00`. No span id: `TraceId=`. No trace id: no trace token.

`ConsoleTextProperties` default: the summary's token id (caller identity on the console without OTLP) and its fields as keys (filter by `StatusCode=` or `Path=`, though also in `Message`). Add your identity properties. A configured list replaces the default, so keep the entries you want.

```json
{
  "StepUp": {
    "EnableConsoleLogging": true,
    "ConsoleFormat": "Text",
    "ConsoleTextProperties": [ "Jti", "UserId", "ClientId" ]
  }
}
```

**Optional: File Sink** (archival/compliance): daily rolling files, 30-day retention, enabled by the `logFilePath` parameter of `AddStepUpLogging()`.

**Config-Declared Sinks**: `Serilog:WriteTo` sinks get gated logs and bypass-routed events (immediate logs, request summaries, pre-error buffer flushes). Each entry is built once and shared by both loggers, so a config File sink needs no `shared: true` (ADR 0003).

## Security

Three properties to understand before deploying:

### Client IP is only as trustworthy as your proxy configuration

`X-Forwarded-For` is client-supplied and spoofable. Setting `TrustForwardedHeaders:
true` blindly trusts its first entry as `ClientIp`, so any caller can forge the logged IP.
Use it only behind a proxy you fully control. By default `ClientIp` is `HttpContext.Connection.RemoteIpAddress`, no XFF. Behind a reverse proxy, configure ASP.NET Core's [`ForwardedHeadersMiddleware`](https://learn.microsoft.com/aspnet/core/host-and-deploy/proxy-load-balancer) with your known proxies so `Connection.RemoteIpAddress` is the real client, and keep `TrustForwardedHeaders` `false`. Unless `ClientIpLogging` is `Off`, the header is logged as `ForwardedFor` (redacted, masked per entry under `Prefix`).

### Redaction: always-on for request data, opt-in for application logs

`RedactionRegexes` always covers the request path (summary `Path`, the "HTTP ..." event's `RequestPath`, the `LogRequest` span's `http.target`), query strings, route values, headers and bodies. Also path properties of every exported event, summary and buffer flush included: the `RequestPath` the ASP.NET Core hosting scope adds during a request, and the `Path` of `Microsoft.AspNetCore.Hosting.Diagnostics` events. Outbound: the `Uri` of `System.Net.Http.HttpClient.*` events (.NET masks its query as `?*`), the outbound summary `Path`, and header values (sensitive and unlisted ones masked as `*`). `ExcludePaths` matches the raw path. Message text is **not** scanned: the secret in `logger.LogInformation("token={T}", secret)` stays.

`RedactLogEventProperties: true` also sweeps string properties of app events, so that secret **is** redacted.
- Nested too: `{@user}` objects, sequences, dictionaries, structured `ExceptionDetail`. No match: type and structure kept. Dictionary keys are never redacted.
- URI-like values (`PathString`, `QueryString`, `HostString`, `Uri`) match on `ToString()` (`Uri`: the decoded form the exporter renders) and export as the redacted string on a match. Numbers, GUIDs, dates and other non-strings are left alone.
- Exception message, stack trace and full text are redacted. The replacement's OTLP `exception.type` is `Lukdrasil.StepUpLogging.RedactedException`, its text starts with the original type name.
- Template text is untouched: `logger.LogInformation($"token={t}")` bakes the value in, makes no property, and is logged verbatim. Never interpolate secrets.
- Skips the twelve top-level properties the library stamps (`TraceId`, `SourceContext`, `ServiceInstanceId`, nine more, listed with reasons in the `RedactLogEventProperties` XML doc).
- Misses the four events written straight to the bypass logger (request summary, startup level-ordering warning, step-up and step-down warnings): no root enrichment.

`RedactionExemptProperties`: names the patterns never touch, for IDs a broad pattern would mask. A UUID pattern turns Keycloak's `jti` (`onrtac:<uuid>`) into `onrtac:[REDACTED]`.
- Default `["Jti", "Sid"]`: `Jti` (token id) and `Sid` (session id) keep their value on the request summary, the completion event and, with `RedactLogEventProperties`, in the sweep. `[""]` exempts nothing.
- By name only, ordinal, case-sensitive: a secret under a listed name exports in clear. The same UUID in the path or another property is still redacted.
- Path, query string, headers, route values and body are always redacted.

```json
{
  "StepUp": {
    "RedactionRegexes": [ "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}" ],
    "RedactionExemptProperties": [ "Jti", "Sid" ]
  }
}
```

Cost of the flag:
- Gated like the other root enrichers: sweeps only events some sink can use, at or above `min(live level switch, StepUpLevel, Error)` or marked `IsImmediate` or `IsRequestSummary`. Skipped: a `Debug` event the switch drops and nothing reads, and events a `Serilog:MinimumLevel:Override` drops before enrichment.
- With the `configure` hook the gate is off (its sinks on the Verbose root see every event), so every event reaching the root is swept.
- Per event: one regex replace per pattern per non-excluded string value, nested included, scaling with value length. If all patterns are linear-time and share options, a value matching none costs one scan for the whole list.
- No figure published: numbers from sample patterns would not transfer to yours. The lever: keep `RedactionRegexes` short and each pattern narrow, not open-ended.
- Flag off, or no patterns: enricher not registered, no per-event cost.

Gate side effect: a root `Serilog:Filter` sees skipped events unredacted. A filter only decides, so this matters only if yours logs or forwards what it inspects. The library's sinks refuse skipped events, except in the narrow race of ADR 0026 D3: a log call from a root filter or a `SelfLog` handler between the gate and `StepUpSink` can pass one event unenriched and unredacted, and only if the switch was also lowered by hand in that window.

### Sustained-error cost amplification

Step-up raises verbosity and telemetry cost on errors. `MaxContinuousStepUpSeconds` caps one *continuous* window, then starts a cooldown. An attacker pacing triggers just past each cooldown still gets sustained verbosity at a lower duty cycle. By design (ADR 0010): malicious and legitimate error bursts look alike. Collector-side sampling, quotas or rate limits are the backstop for uncapped cost, especially with the cap off (`MaxContinuousStepUpSeconds = 0`, the default).

## License

MIT © Lukdrasil
