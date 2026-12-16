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
4. Pick an output: `OTEL_EXPORTER_OTLP_ENDPOINT` for a collector, or `SerilogStepUp:EnableConsoleLogging=true` for stdout.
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

`AddStepUpLogging()` swaps the host's logging for Serilog and reads the `SerilogStepUp` section.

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
| Console (container stdout) | `SerilogStepUp:EnableConsoleLogging` = `true` | Without a collector no output is on. `ConsoleFormat` = `Text`: one readable line per event, not JSON |
| Behind your own reverse proxy | `SerilogStepUp:TrustForwardedHeaders` = `true`, with `ForwardedHeadersMiddleware` | Else `ClientIp` is the proxy's address |
| App is a reverse proxy or BFF | `SerilogStepUp:TreatServerErrorStatusAsError` = `false` | A relayed backend 5xx no longer steps up |

Startup writes one line with the result, for example
`StepUp logging: Mode Auto, BaseLevel Warning, StepUpLevel Information for 3 s; outputs OTLP http://collector:4317; framework defaults Recommended; request summary off`.
Check it after the first deploy. `outputs none` means no log leaves the process.

### What you get by default

| Behaviour | Default |
|---|---|
| Normal export | `Warning`, `Error`, `Fatal` from every category |
| On an `Error` or `Fatal` | `Information`+ from every category for 3 s, except [framework categories](#framework-category-defaults) (stay `Warning`). Each error restarts the 3 s, no cap |
| Events before an error | Unexported `Information`+ events held in memory (100 per request, 1024 requests). Exported with the request's error, else dropped |
| Framework categories | ASP.NET Core hosting, routing, MVC, HTTP results, static files, HttpClient, Polly, EF Core commands and infrastructure, Npgsql commands: `Warning`+ even when stepped up, never flushed. CORS, YARP forwarder: `Warning`, but flushed. Health check results never trigger a step-up |
| OTLP export | On if `OTEL_EXPORTER_OTLP_ENDPOINT` is set, else off |
| Console and file output, per-request summary, outbound request summary, request body capture | Off |
| Request completion event | One per request: `Information`, 4xx `Warning`, 5xx or unhandled exception `Error`. Normal export rules, so usually only from `Warning` |
| Excluded paths | `/healthz`, `/metrics`, `/health` |
| Redaction | `Authorization`, `Proxy-Authorization`, `Cookie`, `X-API-Key`, `X-Auth-Token`, `X-Access-Token` and other credential headers always. No regex patterns |
| Client IP | Not logged or audited. `ClientIp`, `ForwardedFor`, `SourceIp` omitted. `X-Forwarded-For`, `Forwarded`, `X-Real-IP`, `X-Original-For` masked in logged headers ([Client IP](#ip-address-detection)) |
| Enrichment | `Application`, `Environment`, `MachineName`, trace and span ids, structured exception details |
| Invalid configuration | Host won't start, error names each bad key and value. Unknown `SerilogStepUp` keys warned |

### Typical setups

**Production with a collector.** No `SerilogStepUp` settings:

```bash
OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4317
OTEL_SERVICE_NAME=orders-api
OTEL_RESOURCE_ATTRIBUTES=deployment.environment=production
```

**Container that logs to stdout only:**

```json
{ "SerilogStepUp": { "EnableConsoleLogging": true, "ConsoleFormat": "Text" } }
```

**Local development, everything visible:**

```json
{
  "SerilogStepUp": {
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

Bound from `SerilogStepUp`: `appsettings.json`, `appsettings.{Environment}.json`, environment variables. Env vars join the path with `__` (`SerilogStepUp__DurationSeconds=300`, `SerilogStepUp__ExcludePaths__0=/health`) and beat JSON. Code beats configuration:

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
- `OtlpEndpoint` and other OTLP keys under `SerilogStepUp`: use the `OTEL_*` environment variables.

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

How category options combine: [Category Control](#category-control).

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
| `AdditionalExcludePaths` | none | Added to `ExcludePaths` (or its defaults if unset). `SerilogStepUp__AdditionalExcludePaths__0=/.well-known/*` adds one path, defaults kept |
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

All options and defaults: [Configuration Options](#configuration-options).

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
- A `Warning` per unknown `SerilogStepUp` key (misspelled `BaseLvel`, or `OtlpEndpoint`). Key ignored.
- A `Warning` per no-effect value: `ConsoleFormat` with `EnableConsoleLogging` `false`, `RedactLogEventProperties` without `RedactionRegexes`.
- A `Warning` per `Serilog:MinimumLevel:Override` hiding exportable events ([Where options are set](#where-options-are-set)).
- A `Warning` per visible outbound header that is also sensitive, as it stays masked ([Outbound header values](#outbound-header-values)).
- A `Warning` per `Serilog:WriteTo` entry `Console` with `EnableConsoleLogging` `true`, or `OpenTelemetry` with `EnableOtlpExporter` `true`. The library writes there too, so each event doubles. Remove the entry.

An invalid value stops startup with an `OptionsValidationException` naming each bad key and its value, for example
`SerilogStepUp:BaseLevel must be a Serilog level name (Verbose, Debug, Information, Warning, Error, Fatal), got 'Warnign'.`

## Request Logging

`UseStepUpRequestLogging()` has its own request logging options. `Configure<RequestLoggingOptions>` does not affect it.

Do not add Serilog's `UseSerilogRequestLogging()`. It writes a second, unredacted completion event per request. On the first such foreign event the library logs one Warning naming `UseSerilogRequestLogging` (remove it). The event itself is exported or dropped as before. The library sees it only if it goes through the StepUp logger. With `SetStaticLogger` false (default) and no `RequestLoggingOptions.Logger`, Serilog.AspNetCore writes to the static `Log.Logger`, so no Warning.

The middleware adds to each request:

### Captured Information

- **RequestPath**: trailing slashes removed
- **QueryString**
- **RouteParameters**: e.g. `{id}`, `{role}`. A value inside a redacted part of the path becomes `[REDACTED]`
- **Headers**: sensitive ones redacted
- **ClientIp**: `Connection.RemoteIpAddress`, or the first `X-Forwarded-For` entry with `TrustForwardedHeaders` (see [Security](#security)), as `ClientIpLogging` says. Omitted when unknown or `Off`
- **RequestBody**: POST/PUT/PATCH, with `CaptureRequestBody` while stepped up

Path, query and route values are redacted by `RedactionRegexes`.

### Example Log Output

```json
{
  "Timestamp": "2025-01-08T12:34:56.789Z",
  "Level": "Information",
  "MessageTemplate": "HTTP {Method} {Path} responded {StatusCode} in {Elapsed:0.00}ms",
  "RequestPath": "/api/users/123",
  "RouteParameters": {
    "id": "123"
  },
  "QueryString": "?filter=active&sort=name",
  "Headers": {
    "content-type": "application/json",
    "user-agent": "Mozilla/5.0",
    "authorization": "[REDACTED]",
    "cookie": "[REDACTED]"
  },
  "ClientIp": "198.51.100.100",
  "RequestBody": "{\"name\": \"John Doe\", \"password\": \"[REDACTED]\"}"
}
```

### Request summary

With "AlwaysLogRequestSummary", each completed request gets one summary event at "RequestSummaryLevel". With "AlwaysLogOutboundRequestSummary", so does each `IHttpClientFactory` client call. Shared template:

```
{Direction} {Method} {Path} {StatusCode} {ElapsedMs} ms {ClientKind} {UserAgent}
```

`Direction`: `Inbound` or `Outbound`. `UserAgent`: the redacted header, or `(none)` if missing or blank. `StatusCode`: omitted for a failed outbound call.

**ClientKind**: first case-insensitive substring match on the raw (pre-redaction) User-Agent, in table order.

| ClientKind | User-Agent contains |
|---|---|
| `HealthProbe` | `kube-probe/`, `ELB-HealthChecker`, `GoogleHC`, `AlwaysOn` |
| `Bot` | `bot`, `crawler`, `spider`, `Slurp` |
| `Tool` | `curl/`, `Wget/`, `PostmanRuntime/`, `insomnia/` |
| `Library` | `python-requests/`, `Go-http-client/`, `okhttp/`, `Java/`, `axios/`, `node-fetch`, `Apache-HttpClient/` |
| `Browser` | `Mozilla/` (checked last, bots send it too) |
| `Unknown` | anything else |
| `None` | no header |

User-Agent is client-supplied and spoofable: `ClientKind` is a filter label, not identity. An authenticated caller's identity is in `ClientId`.

**RequestSummaryDetail** (`Full` default, `Compact`, `Minimal`) picks the fields. The message text never changes. `Full`: every pre-6.3.0 property. `Minimal`: the `Compact` fields under short keys, template too (`{dir} {mth} {path} {sc} {ms} ms {ck} {ua}`):

| Key | `dir` | `mth` | `path` | `sc` | `ms` | `ck` | `ua` | `rt` | `ab` | `cid` | `ip` | `jti` | `sid` | `hc` | `host` |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Field | `Direction` | `Method` | `Path` | `StatusCode` | `ElapsedMs` | `ClientKind` | `UserAgent` | `Route` | `Aborted` | `ClientId` | `ClientIp` | `Jti` | `Sid` | `HttpClientName` | `Host` |

`IsRequestSummary` keeps its name. Redaction runs before renaming, so `RedactionExemptProperties` takes field names (`Jti`, `Sid`). `ConsoleTextProperties` matches by key, so list short keys (`jti`, `sc`, ...) for `Minimal`. There it defaults to `["jti", "mth", "path", "sc", "ms"]`, and the `Text` console line uses short keys too (`t`, `l`, `tid` or `tp`, `src`, `msg`, `ex`):

```text
t=17:13:45.110 l=INF tid=55b5a5163e2d4b008bfa8938d5189c3c msg="Outbound GET /v1/items 200 2.1677 ms Unknown MyApp/1.0" mth=GET path=/v1/items sc=200 ms=2.1677
```

| Inbound field | Compact | Full | Source |
|---|---|---|---|
| `Direction`, `Method`, `Path`, `StatusCode`, `ElapsedMs` | yes | yes | `Inbound`. Path trailing slashes trimmed, redacted |
| `ClientKind`, `UserAgent` | yes | yes | User-Agent, redacted. `(none)` if missing |
| `Route` | yes | yes | matched template, e.g. `/orders/{id}` |
| `Aborted` | yes | yes | `true` if the client aborted, else omitted |
| `ClientId` | yes | yes | `azp` claim, else `client_id`. Redacted unless in `RedactionExemptProperties` |
| `ClientIp` | yes | yes | `Connection.RemoteIpAddress`, or first `X-Forwarded-For` entry with `TrustForwardedHeaders` ([Security](#security)), per `ClientIpLogging` (on 4xx, `ClientIpLoggingOnClientError` if higher). Omitted under `Off` |
| `RemoteIp`, `RemotePort` | yes | yes | connection address (only with `TrustForwardedHeaders`) and source port. Only in effective mode `Full` |
| `Jti` | yes | yes | `jti` claim. Unredacted by default (`RedactionExemptProperties`) |
| `Sid` | yes | yes | `sid` claim, else `ClaimTypes.Sid`. Unredacted by default (`RedactionExemptProperties`) |
| `Protocol`, `Scheme`, `Host` | | yes | request line. `Host` redacted |
| `RequestContentLength`, `ResponseContentLength` | | yes | when known |
| `IsAuthenticated`, `AuthScheme` | | yes | `User.Identity` |
| `EndpointName` | | yes | `Endpoint.DisplayName` |
| `QueryString`, `RouteParameters` | | yes | redacted |
| `ForwardedFor` | | yes | `X-Forwarded-For`, redacted, untrusted, per `ClientIpLogging`. Omitted under `Off` |

Not logged: `Referer`, `sub`, email and name claims, cookies, `Authorization`.

**RequestSummaryOnError** (`Keep` default): `Omit` writes one line per failed request (status >= 400 or unhandled exception), not two. If its completion event is exported, that event carries the summary fields (at `RequestSummaryDetail`, same keys) and no summary is written. If not (e.g. a 4xx `Warning` under `BaseLevel` `Error`), the summary is written, so every request keeps at least one line. A 2xx always gets its summary. See ADR 0043.

Summary events carry "IsRequestSummary". The library's BypassSink exports them independently of the StepUp level switch (base Warning) and the step-up flow.

### Outbound request summary

`AlwaysLogOutboundRequestSummary` = `true` adds an outermost handler to every `IHttpClientFactory` client: a call retried by a resilience handler is summarized once, with its final status. Same bypass logger, `RequestSummaryLevel` and `RequestSummaryDetail`. A failing call is rethrown unchanged.

| Outbound field | Compact | Full | Source |
|---|---|---|---|
| `Direction`, `Method`, `Path`, `StatusCode`, `ElapsedMs` | yes | yes | `Outbound`. Path without query, redacted. No `StatusCode` on failure |
| `ClientKind`, `UserAgent` | yes | yes | outgoing header. `(none)` if missing (the .NET default) |
| `HttpClientName` | yes | yes | factory client name. `(default)` for the unnamed client |
| `Host` | yes | yes | request URI host and port, redacted |
| `Protocol` | | yes | response HTTP version |
| `RequestContentLength`, `ResponseContentLength` | | yes | when the content headers know it |
| `ExceptionType` | | yes | full exception type name of a failed call |

Not summarized: the audit client `Lukdrasil.StepUpLogging.Audit` and the OTLP exporter clients `OtlpTraceExporter`, `OtlpMetricExporter`, `OtlpLogExporter` (an export must not cause another export), and an `HttpClient` made with `new HttpClient()`. Outbound summaries have no `Jti` or `Sid`. The option is read once at registration. See docs/adr/0032-request-summary-direction-detail-outbound.md.

### Example Request Summary Log

```json
{
  "Timestamp": "2025-01-08T12:34:56.789Z",
  "Level": "Information",
  "MessageTemplate": "{Direction} {Method} {Path} {StatusCode} {ElapsedMs} ms {ClientKind} {UserAgent}",
  "Direction": "Inbound",
  "Method": "POST",
  "Path": "/api/users",
  "StatusCode": 201,
  "ElapsedMs": 45.23,
  "ClientKind": "Browser",
  "UserAgent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36",
  "Route": "/api/users",
  "ClientIp": "198.51.100.100",
  "Protocol": "HTTP/2",
  "Scheme": "https",
  "Host": "api.example.com",
  "RequestContentLength": 58,
  "IsAuthenticated": false,
  "EndpointName": "HTTP: POST /api/users",
  "ForwardedFor": "203.0.113.42, 198.51.100.100",
  "IsRequestSummary": true
}
```

### Which requests count as errors

The completion event's level trips step-up and flushes the pre-error buffer, so it is kept narrow:

| Outcome | Level |
|---|---|
| Excluded path (`ExcludePaths`, `AdditionalExcludePaths`) | Verbose |
| Client aborted (closed tab, reload, dropped connection) | Information |
| Unhandled exception | Error |
| Status >= 500, no exception | Error, or Warning when `TreatServerErrorStatusAsError` is `false` |
| Status >= 400 | Warning |
| Otherwise | Information |

Aborts log at Information: a disconnect is not an app failure. Otherwise any caller, anonymous routes included, could flush the buffer and step up the instance by disconnecting. A real exception on an aborted request is still Error.

Behind a reverse proxy or BFF, set `TreatServerErrorStatusAsError` to `false`: a relayed backend 5xx logs at Warning and skips the trigger. Your own unhandled exceptions stay Error.

### IP Address Detection

`ClientIpLogging` (logs) and `ClientIpAudit` (audit `SourceIp`) set whether the client address is written (ADR 0042):

| Mode | Written |
|---|---|
| `Off` (default) | Nothing. `ClientIp`, `ForwardedFor`, `SourceIp` omitted. IP headers redacted in logged `Headers` |
| `Prefix` | Client prefix: /24 IPv4, /48 IPv6, IPv4-mapped as IPv4. `ForwardedFor` masked per entry. Unparseable value omitted. IP headers redacted in logged `Headers` |
| `Full` | Address unchanged (as 8.x), plus `RemotePort` (and `RemoteIp` with `TrustForwardedHeaders`) |

On 400-499, `ClientIpLoggingOnClientError` (default `Full`) applies when higher than `ClientIpLogging`, so likely attacks log the caller's full address and port (ADR 0044). `Off` logs 4xx like other requests.

Only the logs change. Request headers reach your app and downstream services unchanged. All options: [CONFIGURATION.md](CONFIGURATION.md).

`ClientIp` source:

1. **Default (`TrustForwardedHeaders: false`)**: `HttpContext.Connection.RemoteIpAddress`. `X-Forwarded-For` (XFF) is client-supplied and spoofable, so it is **not** trusted. Unless `ClientIpLogging` is `Off`, XFF is logged as `ForwardedFor` (redacted) for diagnostics.
2. **`TrustForwardedHeaders: true`**: first `X-Forwarded-For` entry if present (v2 behavior). Only behind a reverse proxy you control **and** with `ForwardedHeadersMiddleware` configured. See [Security](#security).
3. **Graceful degradation**: no `ClientIp` if detection fails.

To change where summaries go, register a summary logger in DI when calling AddStepUpLogging, or configure the default sinks. Only one DI-managed summary logger is allowed (no unmanaged CreateLogger instances).


### Sensitive Header Redaction

Built-in, masked in inbound request logs and `IHttpClientFactory` client header logs: `Authorization`, `Cookie`, `Set-Cookie`, `X-API-Key`, `X-Auth-Token`, `X-Access-Token`, `Authorization-Token`, `Proxy-Authorization`, `Proxy-Authenticate`, `Authentication-Info`, `X-Amz-Security-Token`, `Sec-WebSocket-Key`.

Add more:

**appsettings.json:**
```json
{
  "SerilogStepUp": {
    "AdditionalSensitiveHeaders": [
      "X-Custom-Secret",
      "X-Internal-Token",
      "X-Database-Password"
    ]
  }
}
```

**Programmatically:**
```csharp
builder.AddStepUpLogging(opts =>
{
    opts.AdditionalSensitiveHeaders = new[]
    {
        "X-Custom-Secret",
        "X-Internal-Token"
    };
});
```

### Sensitive query parameters

Values masked as `[REDACTED]` (name kept) in every logged inbound query (completion event `QueryString`, request summary, ASP.NET Core hosting events' `QueryString`), with or without `RedactionRegexes`:
`password`, `passwd`, `pwd`, `secret`, `client_secret`, `token`, `access_token`, `refresh_token`, `id_token`, `api_key`, `apikey`, `code`, `sig`, `signature`, `X-Amz-Signature`, `X-Amz-Credential`, `X-Amz-Security-Token`.

- Names match decoded, case-insensitive. Repeats are each masked: `?password=x&Token=y&q=ok` logs as `?password=[REDACTED]&Token=[REDACTED]&q=ok`.
- `RedactionRegexes` run afterwards.
- `AdditionalSensitiveQueryParameters` adds names. `SensitiveQueryParameters` replaces the list (e.g. to log `code` when it is not an OAuth authorization code). A blank entry in either fails startup.

```json
{
  "SerilogStepUp": {
    "AdditionalSensitiveQueryParameters": [ "otp" ]
  }
}
```

### Outbound header values

Since .NET 9, `IHttpClientFactory` clients log every header value as `*` in their header Trace events (EventId 102 and 103). The library unmasks the visible outbound headers on every client, the rest stay `*` (ADR 0048). Built-in list: `User-Agent`, `Accept`, `Content-Type`, `Content-Length`, `traceparent`, `X-Request-Id`, `X-Correlation-Id`, `Request-Id`, `Date`, `Allow`, `Retry-After`, `RateLimit`, `RateLimit-Policy`, `X-RateLimit-Limit`, `X-RateLimit-Remaining`, `X-RateLimit-Reset`, `Server`, `Via`.

```json
{
  "SerilogStepUp": {
    "AdditionalVisibleOutboundHeaders": [ "x-ms-request-id", "WWW-Authenticate" ]
  }
}
```

- `VisibleOutboundHeaders` replaces the list (`[]` masks all, as before 10.2.0). `AdditionalVisibleOutboundHeaders` adds to it. Case-insensitive.
- A client's own `RedactLoggedHeaders` overrides this for that client. Your `ConfigureHttpClientDefaults(b => b.RedactLoggedHeaders(...))` wins only if registered after `AddStepUpLogging`.
- Always `*`: the sensitive headers above, and the client IP headers unless `ClientIpLogging` is `Full`. The audit and OTLP exporter clients mask every value.
- Visible values are logged as is. `RedactionRegexes` apply only with `RedactLogEventProperties` on.
- These `Trace` events of `System.Net.Http.HttpClient` are floored at `Warning` by the [framework defaults](#framework-category-defaults). They export only when a `CategoryFloors` entry or Diagnostic mode lowers the floor and the level is `Verbose`, e.g. a `"System.Net.Http.HttpClient": "Verbose"` floor with `StepUpLevel` `Verbose`, or `Diagnostic` mode with `DiagnosticLevel` `Verbose`.

## OpenTelemetry Activities & Instrumentation

Requests get OpenTelemetry `Activity` spans for distributed tracing. On by default.

### Activity Instrumentation Points

| Activity | Type | Created |
|---|---|---|
| `LogRequest` | `Server` | Every HTTP request |
| `TriggerStepUp` | `Internal` | Error detected |
| `PerformStepDown` | `Internal` | Duration expires |
| `ApplyRedaction` | `Internal` | Per redaction pattern |
| `CaptureRequestBody` | `Internal` | Step-up active |
| `FlushBufferedEvents` | `Internal` | Error occurs, pre-error buffer flushes |

### Enable/Disable Activities

On by default, once OTEL is registered:

```json
{
  "SerilogStepUp": {
    "EnableActivityInstrumentation": true
  }
}
```

Opt out:

```csharp
builder.AddStepUpLogging(opts =>
{
    opts.EnableActivityInstrumentation = false;  // Disable activity creation
});
```

### Zero Overhead When OTEL Not Registered

Without OpenTelemetry in the container, activities are created but not propagated. They are internal, so no overhead. The flag has no effect.

### Example with Aspire Observability

```csharp
var builder = WebApplication.CreateBuilder(args);

// ConfigureOpenTelemetry() automatically registers traces
builder.AddServiceDefaults();

builder.AddStepUpLogging(opts =>
{
    opts.EnableActivityInstrumentation = true;  // Default
});

var app = builder.Build();
app.UseStepUpRequestLogging();
app.Run();

// Activities now visible in:
// - Grafana Tempo / Jaeger
// - Application Insights
// - Custom OTEL collectors
```

## Manual Control

Endpoints to trigger step-up or read status:

```csharp
app.MapPost("/stepup/trigger", (StepUpLoggingController controller) =>
{
    controller.Trigger();
    return Results.Ok(new { message = "Step-up activated" });
});

app.MapGet("/stepup/status", (StepUpLoggingController controller) =>
{
    return Results.Ok(new { active = controller.IsSteppedUp, level = controller.CurrentLevel.ToString() });
});
```

`CurrentLevel` is the minimum level the step-up sinks export at now. `AddStepUpLogging` creates the controller. Resolve it from the container.

## Pre-Error Buffering

Keeps recent events in memory per request and flushes them on an error. You get context for the error with no extra verbosity normally.

### How It Works

1. **Buffering**: Non-error events at or above the resolved `StepUpLevel` go to a ring buffer per OpenTelemetry trace ID (one per request). Lower events are never buffered. `StepUpLevel` `"Verbose"` buffers everything.
2. **Flush**: An `Error` or `Fatal` event writes that request's buffer to the output.
3. **Memory**: LRU eviction. Buffer size and active contexts are capped.
4. **Exactly once**: Only held-back events (not exported by the step-up gate) are buffered. An event exports once: now at the current level, or in the flush. `NeverStepUpCategories` events are still held and flushed.
5. **Shutdown**: Events still buffered at shutdown with no error are dropped.
6. **Excluded categories**: Events below `Warning` under a `PreErrorBufferExcludeCategories` prefix are never held, so an error does not export them. Other categories of the trace still flush.
7. **Framework categories**: With `FrameworkCategoryDefaults` `Recommended` (default), Hosting, Routing, `HttpClient`, EF Core commands and other framework categories are not held below `Warning` either. See [Framework category defaults](#framework-category-defaults).

### Configuration

appsettings.json:

```json
{
  "SerilogStepUp": {
    "EnablePreErrorBuffering": true,
    "PreErrorBufferSize": 100,
    "PreErrorMaxContexts": 1024
  }
}
```

| Option | Default | Effect |
|---|---|---|
| `EnablePreErrorBuffering` | `true` | On/off |
| `PreErrorBufferSize` | `100` | Max events per request, oldest dropped |
| `PreErrorMaxContexts` | `1024` | Max request contexts, oldest evicted |
| `PreErrorBufferExcludeCategories` | `[]` | `SourceContext` prefixes not buffered below `Warning` |

**Keep framework categories out of the flush:**

`PreErrorBufferExcludeCategories` keeps framework categories at `Warning` in `Auto` mode even when a trace fails. Prefix rule as for `NeverStepUpCategories`. Blank entries ignored.

```json
{
  "SerilogStepUp": {
    "PreErrorBufferExcludeCategories": [ "Microsoft.AspNetCore.Routing", "Microsoft.AspNetCore.Hosting", "Polly" ]
  }
}
```

- Only the buffer is filtered. What the current level or a `CategoryFloors` floor lets through still exports. So Diagnostic mode still exports these at `DiagnosticLevel`.
- Their `Warning` events are still held and flushed (e.g. at `BaseLevel` `Error`).

In code:

```csharp
builder.AddStepUpLogging(opts =>
{
    opts.EnablePreErrorBuffering = true;
    opts.PreErrorBufferSize = 200;      // Capture more events per request
    opts.PreErrorMaxContexts = 512;     // Fewer concurrent requests in memory
});
```

### Benefits

- Context before an error (headers, SQL, business logic) without debug logging for every request.
- Per-request buffers. No global state that grows without bound.
- Limits tunable to memory and traffic.
- No code changes.

### Example Scenario

Without buffering:
```
[Warning] Request started: GET /api/users/123
[Error] User not found (id=123)
```

With buffering:
```
[Information] Request started: GET /api/users/123
[Debug] Querying user database: SELECT * FROM Users WHERE Id = @id
[Debug] Query parameters: @id = 123
[Debug] Database response: no rows
[Error] User not found (id=123)
```

The `Debug`/`Information` events were buffered and flushed on the error.

## Immediate Logging

`LogImmediate*` extension methods and `BeginImmediateScope` make an event **always export**, whatever the step-up level. Use for audit, billing or key lifecycle events.

Immediate events bypass the step-up `LoggingLevelSwitch` and go straight to the configured sinks. They skip the pre-error buffer, so a flush never duplicates them.

### Extension Methods

```csharp
using Lukdrasil.StepUpLogging;

// Single-event helpers
logger.LogImmediateInformation("Payment processed: {OrderId}", orderId);
logger.LogImmediateWarning("Rate limit approaching for {ClientId}", clientId);
logger.LogImmediateError("Checkout failed: {Reason}", reason);
logger.LogImmediateError(ex, "Unhandled exception during {Operation}", op);

// Generic level variant
logger.LogImmediate(LogLevel.Information, "Audit: {Action} by {User}", action, user);
logger.LogImmediate(LogLevel.Warning, ex, "Retrying {Operation}", op);
```

### Scope Variant

Every event inside `BeginImmediateScope` exports immediately:

```csharp
using (logger.BeginImmediateScope())
{
    logger.LogInformation("Step 1 complete");
    logger.LogInformation("Step 2 complete");
    logger.LogWarning("Step 3 skipped");
}
```

### When to Use

| Scenario | Use |
|---|---|
| One critical event | `LogImmediateError` / `LogImmediateWarning` |
| Related events that must all export | `BeginImmediateScope` |
| Diagnostics shown only when stepped up | Standard `logger.Log*` |

### Metrics

Meter `StepUpLogging.Immediate`:

- `immediate_processed_total`: events forwarded via `BypassSink`

## Audit Logging

Audit records answer "who did what, to what, with what outcome?" for regulators and security incidents. StepUpLogging writes them to your durable store. Step-up gating never drops them.

### Setup

Implement `IAuditEventSink` over a durable store ([Example Production Sink](#example-production-sink) uses a database). Register it with `AddAuditLogging`:

```csharp
using Lukdrasil.StepUpLogging;

// In Program.cs — DbAuditSink is the sink from "Example Production Sink" below
builder.AddStepUpLogging();  // Required: audit uses its client-IP rules
builder.AddAuditLogging<DbAuditSink>();
```

Records must persist. Audit in memory or nowhere is worse than none, because people rely on it. So the package ships no `IAuditEventSink`.

**`AddAuditLogging` requires `AddStepUpLogging`** for the client IP, from the same `TrustForwardedHeaders` policy as request logging. Order does not matter (both only register). Without it, **the host refuses to start**, naming both methods, so no request goes unaudited.

To disable audit (e.g. in development), skip `AddAuditLogging`. No config flag:

```csharp
if (!builder.Environment.IsDevelopment())
{
    builder.AddAuditLogging<MyProductionAuditSink>();
}
```

### Recording Audit Events

Inject `IAuditLogger<T>` (scoped) and call `AuditAsync`:

```csharp
public sealed class OrderService(IAuditLogger<OrderService> audit, IOrderRepository db)
{
    private readonly IOrderRepository _db = db;

    public async Task CancelOrderAsync(string orderId, string userId)
    {
        try
        {
            // Business logic
            await _db.CancelOrderAsync(orderId);
            
            // Record success with companion log
            var evt = AuditEvent.Success("order.cancel", userId, "user") with
            {
                TargetType = "order",
                TargetId = orderId,
                Data = new Dictionary<string, object?> { { "reason", "customer requested" } }
            };
            
            await audit.AuditAsync(evt, log =>
                log.LogInformation("Order {OrderId} cancelled by {UserId}", orderId, userId)
            );
        }
        catch (NotFoundException)
        {
            await audit.AuditAsync(AuditEvent.Denied("order.cancel", userId, "user") with
            {
                TargetType = "order",
                TargetId = orderId,
                Reason = "order not found"
            });
            throw;
        }
    }
}
```

The order is cancelled before `AuditAsync` runs, so its exception cannot undo that. If an operation must not succeed unaudited, do both in one transaction and commit after the audit write.

### Understanding the Companion Log

Optional `log` writes a log event beside the record:

- **Written as given.** Template text untouched. Property values redacted only with `RedactLogEventProperties`, like every library log. Redaction on the record's library-filled fields comes from extraction, not the template.
- **Log only a summary.** IDs (order, user) and context (outcome, reason) go in `Action`, required fields and `Data`. The narrative goes in the log:
  ```csharp
  var evt = AuditEvent.Failure("user.login", userId, "user") with
  {
      Data = new Dictionary<string, object?> { { "attempt", 3 } }
  };
  
  await audit.AuditAsync(evt, log =>
      log.LogWarning("User login failed after {Attempts} attempts", 3)
  );
  ```
  The record keeps the count (3) as data in your store. The log tells operators the story (failed after N attempts) in telemetry.

### What the Sink Receives

Every `AuditEvent` has:

- **Caller-supplied, required:** `Action` (string, e.g. `"order.cancel"`), `ActorId`, `ActorType` (what `ActorId` is, e.g. `"user"`, `"service"`, `"api-key"`. No default, so no guess passes as fact), `Outcome` (Success/Failure/Denied).
- **Caller-supplied, optional:** `TargetType`, `TargetId`, `Reason`, `Data`, `OldValues`, `NewValues` (state before/after, never redacted, like `Data`. Only changed fields, not whole entities), `OnBehalfOfId`, `TenantId`.
- **Library-filled:** `EventId` (UUIDv7 per call, overwrites a caller value. Retrying or spooling sinks dedupe on it), `TimestampUtc` (UTC), `TraceId`, `SpanId` (from OpenTelemetry), `SourceIp` (below), `UserAgent` (always redacted, see [Security](#security)).

`SourceIp` is written only when `ClientIpAudit` is `Prefix` or `Full` (default `Off`). Same rule as request logging (ADR 0008):

- From `X-Forwarded-For` (only if `TrustForwardedHeaders = true`): client-supplied, so redacted.
- From the connection: set by the network, unforgeable, sent unredacted.

`Data` is **not** copied. A buffering sink sees later mutations. Mutating? Pass a snapshot: `Data = new Dictionary<string, object?>(myDict)`.

### Metrics and Alerting

Meter `StepUpLogging.Audit`:
- `audit_events_total{outcome}`: `Stored` writes only, by outcome (Success, Failure, Denied).
- `audit_events_dropped_total{outcome}`: records a sink discarded on purpose (returned `AuditWriteResult.Dropped`), e.g. under back-pressure. No companion log, `audit_events_total` unchanged. Includes a full encrypted spool, though `AuditAsync` then throws by default.
- `audit_write_failures_total`: sink writes that threw.

**Zero events over a period is an alarm:** audit stopped. Alert on the *rate* of `audit_events_total` over a rolling window:

```promql
# Alert if no audit events in the last hour
rate(audit_events_total[1h]) == 0
```

**Any drop is a separate alarm.** Drops never move `audit_events_total`, so the alarm above stays healthy:

```promql
# Alert if any audit events are being deliberately dropped
audit_events_dropped_total > 0
```

### Example Production Sink

Entity Framework Core, transactionally consistent:

```csharp
public sealed class DbAuditSink(MyDbContext db) : IAuditEventSink
{
    public async ValueTask<AuditWriteResult> WriteAsync(AuditEvent auditEvent)
    {
        db.AuditLogs.Add(new AuditLogEntity
        {
            Action = auditEvent.Action,
            ActorId = auditEvent.ActorId,
            ActorType = auditEvent.ActorType,
            TargetType = auditEvent.TargetType,
            TargetId = auditEvent.TargetId,
            Outcome = auditEvent.Outcome,
            Reason = auditEvent.Reason,
            SourceIp = auditEvent.SourceIp,
            UserAgent = auditEvent.UserAgent,
            TraceId = auditEvent.TraceId,
            TimestampUtc = auditEvent.TimestampUtc,
            Data = JsonSerializer.Serialize(auditEvent.Data)
        });
        
        // Writes in the same transaction as the business operation
        await db.SaveChangesAsync();
        return AuditWriteResult.Stored;
    }
}

// In Program.cs — AddAuditLogging registers the sink itself; a separate
// AddScoped<DbAuditSink>() would just be a second, unused descriptor.
builder.AddAuditLogging<DbAuditSink>(ServiceLifetime.Scoped);
```

**Note:** A working example, not a shipped type. Fit yours to your store and transactions.

### Testing Your Audit Trail

The package writes no audit records for you, so assert they *are* written. In tests, swap in an in-memory double and check its records:

```csharp
using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection.Extensions; // RemoveAll

// Test double only — never wire this in Program.cs; it discards every record on shutdown
public sealed class RecordingAuditSink : IAuditEventSink
{
    // Concurrent, not List<T>: as a singleton this instance is shared by every request the test
    // drives, and each writes on its own thread
    public ConcurrentQueue<AuditEvent> Records { get; } = new();

    public ValueTask<AuditWriteResult> WriteAsync(AuditEvent auditEvent)
    {
        Records.Enqueue(auditEvent);
        return ValueTask.FromResult(AuditWriteResult.Stored);
    }
}

builder.AddStepUpLogging();
// Defensive, not required here since nothing has registered a sink yet: if this recipe instead
// runs against a builder that already carries Program.cs's own AddAuditLogging<DbAuditSink>() call
// (e.g. a test that shares Program.cs's startup code before substituting a sink), a second
// AddAuditLogging call throws, naming both sink types — RemoveAll first avoids that either way.
builder.Services.RemoveAll<IAuditEventSink>();
// Singleton so one instance outlives the request scope the assertions run outside of
builder.AddAuditLogging<RecordingAuditSink>(ServiceLifetime.Singleton);

// ... exercise the operation, then:
var sink = (RecordingAuditSink)host.Services.GetRequiredService<IAuditEventSink>();
var recorded = Assert.Single(sink.Records);
Assert.Equal("order.cancel", recorded.Action);
Assert.Equal(AuditOutcome.Success, recorded.Outcome);
```

Without `RemoveAll`, `AddAuditLogging<RecordingAuditSink>` throws `InvalidOperationException` naming both sinks: *"AddAuditLogging\<RecordingAuditSink\> failed: DbAuditSink is already registered as the IAuditEventSink... call services.RemoveAll\<IAuditEventSink\>() before registering the test sink."*

Also test failure: a throwing sink must abort the operation (exceptions propagate unchanged). A denied operation must still leave a `Denied` record.

## Encrypted Spool Audit Sink

`EncryptedSpoolAuditSink` ships in this package. A durable, at-least-once `IAuditEventSink`: it encrypts each audited write, spools it locally (write-ahead) and sends it to your receiver, one `POST` per record or batched (`DeliveryBatchSize`). A crash between receiver accept and spool-file delete resends the record, so **your receiver must deduplicate on `EventId`**.

### Setup

```csharp
using Lukdrasil.StepUpLogging;
using Lukdrasil.StepUpLogging.Audit.EncryptedSpool;

builder.AddStepUpLogging();
builder.AddEncryptedSpoolAuditSink(options =>
{
    // A mounted volume that outlives the process — never a path inside the deployment artifact,
    // which is replaced on the next restart or rollout and would take spooled records with it.
    options.SpoolDirectory = "/var/lib/myapp/audit-spool";
    options.EndpointBaseUrl = "https://audit-receiver.internal";
    options.ModuleName = "order-service";
    options.Version = "1.4.0";
});

// The consumer's own IAuditPayloadEncryptor — see below — registered separately.
builder.Services.AddSingleton<IAuditPayloadEncryptor, MyAeadEncryptor>();
```

- `AddEncryptedSpoolAuditSink` calls `AddAuditLogging` (do not call it yourself), registers the drain worker (hosted service) and one combined health check.
- No `Enabled` flag: skip the call to keep it off.
- A required option left unset fails startup, naming it.
- Endpoint credentials (bearer token, client certificate) go on the delivery `HttpClient` via `options.ConfigureProducerCredentials`, never on the port or as a key in `EncryptedSpoolOptions`. The worker sends them uninspected.

Only the drain worker retries: `AddEncryptedSpoolAuditSink` strips resilience handlers registered on the delivery `HttpClient` before it, including one from `ConfigureHttpClientDefaults(h => h.AddStandardResilienceHandler())`. `DeliveryTimeout` is the only timeout. Register custom handlers after `AddEncryptedSpoolAuditSink`.

### Options

Set `EncryptedSpoolOptions` in the `AddEncryptedSpoolAuditSink` lambda. Unlike `StepUpLoggingOptions`, it is not bound from `appsettings.json`.

| Option | Default | What it does |
|---|---|---|
| `SpoolDirectory` | *required* | One file per record. Must outlive the process. |
| `EndpointBaseUrl` | *required* | Absolute. Posts go to `{EndpointBaseUrl}/audit`. |
| `ModuleName` | *required* | Producer name, inside the encrypted payload. |
| `Version` | *required* | Producer version, next to `ModuleName`. |
| `MaxPayloadBytes` | 64 KB | Max serialized record. Larger: `AuditAsync` throws at the call site, nothing encrypted or spooled. |
| `SpoolMaxBytes` | 256 MB | Size cap. At this or `SpoolMaxEntries`, new records drop. |
| `SpoolMaxEntries` | 100 000 | Record-count cap. |
| `FullSpoolBehavior` | `Throw` | On a drop: `Throw` throws `AuditRecordDroppedException`, `Drop` returns normally. See [When the spool is full](#when-the-spool-is-full). |
| `SpoolFullRecheckInterval` | 1 s | Full spool re-measured on disk this often (no scans between). Also the window grouping drops into one Critical summary. Must be > 0. |
| `DrainInterval` | 5 s | Poll interval and first backoff wait. |
| `MaxDrainBackoff` | 5 min | Cap of the doubling wait while the endpoint fails. |
| `DeliveryBatchSize` | 1 | Records per request, 1 to 1024. Above 1: one JSON array to `{EndpointBaseUrl}/audit/batch`, which your receiver must implement first (see [Delivery contract](#delivery-contract)). |
| `DeliveryTimeout` | 30 s | Per attempt (whole batch when batching). Timeouts are retried, never dead-lettered. |
| `ShutdownDrainTimeout` | 5 s | Stopping host waits this long for the worker. Nothing lost, next start delivers. |
| `UnreadableRetryLimit` | 10 | Drain cycles a file may fail to open before it is dead-lettered as unreadable. |
| `OldestRecordMaxAge` | none (signal off) | Oldest record older than this: health check reports `OldestRecordStatus`. Must be > 0 when set. See [Health check](#health-check). |
| `OldestRecordStatus` | `Degraded` | Status once `OldestRecordMaxAge` is exceeded. |
| `SpoolWarnStatus`, `SpoolFullStatus`, `UnreachableStatus` | see [Health check](#health-check) | Health check statuses. |
| `ConfigureProducerCredentials` | none | Credentials on the delivery `HttpClient`. |

### When the spool is full

At its cap the spool refuses new records, and both `AuditAsync` overloads throw `AuditRecordDroppedException` (with the record's `EventId`). No operation succeeds without its audit record unnoticed (ADR 0046). Each drop: Critical log, counted on `audit_events_dropped_total` and `audit_spool_rejected_full_total` (not `audit_write_failures_total`), no companion log.

Map it to HTTP yourself:

```csharp
public sealed class AuditDroppedHandler : IExceptionHandler
{
    public ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not AuditRecordDroppedException) return ValueTask.FromResult(false);

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.RetryAfter = "30";
        return ValueTask.FromResult(true);
    }
}

builder.Services.AddExceptionHandler<AuditDroppedHandler>();
builder.Services.AddProblemDetails();
app.UseExceptionHandler();
```

- Audit before the commit or inside its transaction. A throw after commit cannot undo it.
- While full, every audited operation fails until the drain frees room.
- Size `SpoolMaxBytes` and `SpoolMaxEntries` for your longest expected endpoint outage. Alert on the health check (`Unhealthy` from half the cap by default).

To keep working and accept unaudited operations, turn the throw off. `AuditAsync` returns normally, log and metrics unchanged:

```csharp
builder.AddEncryptedSpoolAuditSink(options =>
{
    // ... the required options
    options.FullSpoolBehavior = FullSpoolBehavior.Drop;
});
```

### The encryption port

The sink never sees a key. Your app implements and registers `IAuditPayloadEncryptor`:

```csharp
public interface IAuditPayloadEncryptor
{
    ValueTask<byte[]> EncryptAsync(ReadOnlyMemory<byte> payload);
}
```

- It owns **all** cryptography: algorithm, key material, custody (acquisition, caching, rotation).
- The sink spools and delivers the returned bytes as-is, never interpreting input or output.
- Register it as a **singleton**, **thread-safe**: the singleton sink calls `EncryptAsync` concurrently from every in-flight write. Unsynchronized shared state (cached key, counter-derived nonce) breaks confidentiality of the whole archive, not only some records.
- Its exceptions propagate unchanged from `AuditAsync`, never as a dropped record.

### Delivery contract

The worker posts spooled bytes unchanged as `application/json; charset=utf-8`: one envelope to `{EndpointBaseUrl}/audit`, or, with `DeliveryBatchSize` above 1, up to that many as one JSON array to `{EndpointBaseUrl}/audit/batch` (a run of one still uses `/audit`).

| Response | Meaning | Outcome |
|---|---|---|
| `2xx` | Durably stored (batch: every record) | Deleted from the spool |
| `400`, `409`, `413`, `415`, `422` | Record defective: malformed, conflicting, oversized, wrongly typed, unprocessable | To `dead-letter/`, logged Critical, never retried. A batch is redelivered record by record to `/audit` (its status does not say which record), only a record rejected on its own is dead-lettered |
| Anything else (`3xx`, `401`/`403`/`404`/`405`/`407`, `408`, `429`, `5xx`, network failure, timeout) | Not now, or not the record's fault | Retried with backoff |

Only the status code counts, not even a problem+json body. For a record naming a key the receiver does not know:

- `503` while keys still load (cold start, key store syncing): retried.
- `422` when the key is gone for good: dead-lettered.
- Not `404` or `401` (retried for ever), not `400` (dead-letters a record a key loaded a minute later could store).

Batches:

- Store or reject a batch whole, so `2xx` is true for every record. Still deduplicate on `EventId`. Anything transient resends the whole batch.
- A `413` (or other permanent rejection) on a batch means per-record delivery for that batch on every retry. Keep `DeliveryBatchSize` small enough to fit the receiver's request body limit.

`dead-letter/` sits next to the spool. Nothing in this package deletes from it: it is permanent proof a record never reached the audit store. Clear it by hand, after investigating. Three routes in:

- a permanent rejection (table above),
- a spool file that does not parse as an envelope,
- a file still unreadable after `UnreadableRetryLimit` attempts.

The last two never contact the endpoint. All three make the health check `Unhealthy`, told apart by the `reason` tag on `audit_spool_dead_lettered_total` (see [Metrics](#metrics)).

### Health check

One combined check (tag `audit`) reports the worst of five:

| Condition | Status | Configurable via |
|---|---|---|
| Spool ≥ 50% of cap (writes succeed) | `SpoolWarnStatus` (default `Unhealthy`) | `EncryptedSpoolOptions.SpoolWarnStatus` |
| Spool at 100% of cap (records dropped) | `SpoolFullStatus` (default `Unhealthy`) | `EncryptedSpoolOptions.SpoolFullStatus` |
| `dead-letter/` not empty | `Unhealthy` | not configurable |
| Three failed delivery attempts in a row (a success ends the run) | `UnreachableStatus` (default `Degraded`) | `EncryptedSpoolOptions.UnreachableStatus` (the count is fixed) |
| Oldest record older than `OldestRecordMaxAge` (delivery stuck behind it, any cause. Off unless set) | `OldestRecordStatus` (default `Degraded`) | `EncryptedSpoolOptions.OldestRecordMaxAge`, `EncryptedSpoolOptions.OldestRecordStatus` |

### Metrics

Meter `StepUpLogging.Audit`, like the rest of audit logging:

- `audit_spool_depth`: records spooled.
- `audit_spool_bytes`: bytes spooled.
- `audit_spool_oldest_age_seconds`: age in whole seconds of the oldest record the worker waits on, 0 if empty. Grows while delivery is stuck on one record, however empty the spool. Alert on this, not on depth.
- `audit_spool_rejected_full_total`: records dropped at the cap.
- `audit_spool_drained_total`: records the endpoint confirmed stored.
- `audit_spool_drain_failures_total`: failed attempts, unreadable files and drain-cycle faults (retried, not lost). Can rise with a healthy endpoint, e.g. one file not openable yet.
- `audit_spool_dead_lettered_total`: records moved to `dead-letter/`, tag `reason`: `rejected` (by the receiver), `corrupt` (file does not parse) or `unreadable` (not read within `UnreadableRetryLimit`).
- `audit_encryption_failures_total`: `IAuditPayloadEncryptor` calls that threw (the exception still propagates).

### Logs and traces

A record with a failed attempt is stuck. On its final delivery the worker logs one Information entry:

```
Audit record {SpoolFile} was delivered after {FailedAttempts} failed attempts and removed from the spool; {SpooledRecords} records remain spooled.
```

- A first-attempt delivery logs nothing.
- The closing entry, the retry Warnings and (if dead-lettered instead) the Critical share one TraceId. Search it for the record's whole story.
- In a failed batch, each record joins the head's trace unless it has its own.
- With `BaseLevel` at `Warning`, the Information entry is not exported by default. Adding `Lukdrasil.StepUpLogging.Audit.EncryptedSpool.DrainWorker` to `AlwaysExportCategories` exports it at once, skipping the pre-error buffer. Otherwise the buffer holds and flushes it per record trace, like any traced event.
- Spans `audit.spool.deliver` (one per failed attempt, one when settled) use activity source `StepUpLoggingEncryptedSpoolExtensions.AuditDeliveryActivitySourceName` (`Lukdrasil.StepUpLogging.Audit.Delivery`). The library never registers it. Pass it to `AddSource` to export the spans. Log correlation works without it.
- Stuck state is in memory only. After a restart, a first-attempt delivery in the new process logs nothing.

### The fsync cost

Each write costs one `fsync` before `WriteAsync` returns: the record reaches the device, not just the OS page cache, so a power loss cannot lose a record reported durable.

- Single-digit to tens of milliseconds on ordinary SSDs, more on network storage.
- Paid **on the business path** by the `AuditAsync` caller, not a background thread.
- Audit volume is usually small (mutating operations, not every request), but budget for it: nobody suspects audit until they measure.

Concurrent writers share fsyncs:

- A write with no fsync in flight flushes alone at once.
- Writes arriving meanwhile flush together in the next fsync, as one group file. None returns before it does.
- So per-write cost falls as writers grow. A lone writer pays the same as before.
- Biggest win on btrfs: each new-file fsync also writes about 80 KB of metadata. On LUKS-backed btrfs, 64 concurrent writers wrote 5 KB per record instead of 21 KB, p99 2.9 ms instead of 19.4 ms (ADR 0020 D1).

Version 9.2.0 and earlier cannot read group files. Drain the spool before downgrading.

## Generic host and command-line tools

`AddStepUpLogging` works on `Host.CreateApplicationBuilder()` without HTTP (workers, command-line tools). Skip `UseStepUpRequestLogging` there.

- **Start one `Activity` per operation.** The pre-error buffer keys on `Activity.Current.TraceId`. Without one, all events share a `__global__` buffer, and an error flushes what any operation held back.

  ```csharp
  using (new Activity("import-orders").Start())
  {
      await importer.RunAsync();
  }
  ```

- **Set `OTEL_EXPORTER_OTLP_TIMEOUT` low.** Max milliseconds per OTLP export (default `10000`). Host disposal flushes two loggers, so with a silent collector exit takes about twice that. Use `OTEL_EXPORTER_OTLP_TIMEOUT=1000` to exit within seconds (ADR 0036).
- **Turn off the startup summary.** `SerilogStepUp__WriteStartupSummary=false` drops the one `Information` line per command, and its OTLP export when nothing else logs. Unknown keys and no-effect options still warn.
- **A size-limited text file** needs a `Serilog:WriteTo` File sink. `logFilePath` gives compact JSON, daily, 30 files, no size limit. `shared: true` lets several tool processes share one file:

  ```json
  {
    "Serilog": {
      "WriteTo": [
        {
          "Name": "File",
          "Args": {
            "path": "logs/tool-.log",
            "rollingInterval": "Day",
            "fileSizeLimitBytes": 10485760,
            "rollOnFileSizeLimit": true,
            "retainedFileCountLimit": 10,
            "shared": true,
            "outputTemplate": "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}"
          }
        }
      ]
    }
  }
  ```

  Like every `Serilog:WriteTo` sink it is gated by the step-up level (ADR 0005). Works in a native image without a `Using` entry.

## Native AOT

Built with `IsAotCompatible`. Works in apps published with `<PublishAot>true</PublishAot>` (ADR 0035):

- **The `Serilog` section needs no `Using` for the library's own sinks and enrichers.** Native images cannot scan assemblies, so each `ReadFrom.Configuration` call gets the Serilog assemblies the library references (Console, File, Async, OpenTelemetry, the Thread, Environment, Process and OpenTelemetry enrichers, Compact formatting). JIT is unchanged.
- **Formatter and console theme type strings of those packages (and `JsonFormatter` from Serilog core) work in a native image**: `CompactJsonFormatter`, `RenderedCompactJsonFormatter`, `Serilog.Formatting.Json.JsonFormatter` and the `ConsoleTheme`, `AnsiConsoleTheme` and `SystemConsoleTheme` members such as `Serilog.Sinks.SystemConsole.Themes.AnsiConsoleTheme::Code, Serilog.Sinks.Console`. Other packages' type strings (e.g. a `Serilog.Expressions` formatter) need rooting by the app, e.g. `<TrimmerRootAssembly Include="..." />`.
- **Any other config-only sink or enricher must be named in `Serilog:Using`** and its assembly rooted (`<TrimmerRootAssembly Include="..." />`), or configured in code via the `configure` hook. Includes transitive-only packages like `Serilog.Sinks.Debug`, and the config names of `Serilog.Exceptions` and `Serilog.Enrichers.CallStack`, which the native reader skips on purpose. Use the `EnrichWithExceptionDetails` and `EnrichWithCallStack` options instead.
- **The encrypted spool writes through source-generated JSON**, same bytes. `AuditEvent.Data`, `OldValues` and `NewValues` values must be one of `string`, `bool`, `byte`, `short`, `int`, `long`, `uint`, `ulong`, `float`, `double`, `decimal`, `Guid`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, `JsonElement`, `Dictionary<string, object?>`, `object?[]`, `List<object?>`, `string[]` or `int[]`. Others throw `NotSupportedException` in a native image (JIT falls back to reflection). Pass a DTO as a `JsonElement`: `JsonSerializer.SerializeToElement(dto, MyJsonContext.Default.MyDto)`.
- **`IAuditLogger<T>` needs a reference-type `T`.**

Reflection-based dependencies, with their own trim warnings, that may not fully work in a native image:

- Serilog.Settings.Configuration (the `Serilog` section itself).
- Serilog.Exceptions (`EnrichWithExceptionDetails`).
- Serilog.Enrichers.CallStack (`EnrichWithCallStack`).
- Serilog destructuring (`{@x}` in a message template).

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
  "SerilogStepUp": {
    "EnableConsoleLogging": true,
    "ConsoleFormat": "Text",
    "ConsoleTextProperties": [ "Jti", "UserId", "ClientId" ]
  }
}
```

**Optional: File Sink** (archival/compliance): daily rolling files, 30-day retention, enabled by the `logFilePath` parameter of `AddStepUpLogging()`.

**Config-Declared Sinks**: `Serilog:WriteTo` sinks get gated logs and bypass-routed events (immediate logs, request summaries, pre-error buffer flushes). Each entry is built once and shared by both loggers, so a config File sink needs no `shared: true` (ADR 0003).

## Configuration Options

All options with type and effect: [CONFIGURATION.md](CONFIGURATION.md). "If unconfigured" defaults are replaced by a configured list.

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
| `RequestSummaryDetail` | `Full` | - | `Full`, `Compact`, `Minimal` (`Compact` fields, short keys): summary fields, same message. See [Request summary](#request-summary) |
| `RequestSummaryOnError` | `Keep` | - | `Omit`: a failed inbound request with an exported completion event gets no summary, the event carries its fields |
| `AlwaysLogOutboundRequestSummary` | `false` | - | One summary per `IHttpClientFactory` call, outermost handler, not for audit and OTLP exporter clients. Read once at registration. See [Outbound request summary](#outbound-request-summary) |
| `CaptureRequestBody` | `false` | - | Capture POST/PUT/PATCH bodies during step-up |
| `MaxBodyCaptureBytes` | `16384` | - | Body capture limit |
| `ExcludePaths` | `["/healthz", "/metrics", "/health"]` (if unconfigured) | - | Paths not logged. `[]` excludes nothing |
| `AdditionalExcludePaths` | `[]` | `SerilogStepUp__AdditionalExcludePaths__0` | Added to `ExcludePaths`, same matching. Defaults kept unless `ExcludePaths` is set |
| `RedactionRegexes` | `[]` | - | Patterns. Always on request metadata and bodies, on app log properties with `RedactLogEventProperties`. See [Security](#security) |
| `RedactionExemptProperties` | `["Jti", "Sid"]` (if unconfigured) | `SerilogStepUp__RedactionExemptProperties__0` | Property names never redacted |
| `RedactLogEventProperties` | `false` | - | Opt-in: also redact app log property values |
| `AdditionalSensitiveHeaders` | `[]` | - | Extra sensitive headers, masked in request logging and `IHttpClientFactory` header logs |
| `SensitiveQueryParameters` | built-in list (if unconfigured) | `SerilogStepUp__SensitiveQueryParameters__0` | Values masked as `[REDACTED]` in every logged inbound query, even without `RedactionRegexes`. `[]` masks none. See [Sensitive query parameters](#sensitive-query-parameters) |
| `AdditionalSensitiveQueryParameters` | `[]` | `SerilogStepUp__AdditionalSensitiveQueryParameters__0` | Added to `SensitiveQueryParameters`, built-in kept unless that is set |
| `VisibleOutboundHeaders` | built-in list (if unconfigured) | `SerilogStepUp__VisibleOutboundHeaders__0` | Headers whose values `IHttpClientFactory` header logs show, others `*`. `[]` masks all. Sensitive headers stay masked. Visible values skip `RedactionRegexes` unless `RedactLogEventProperties`. Export only at `Verbose`: `"System.Net.Http.HttpClient": "Verbose"` in `CategoryFloors` plus `StepUpLevel` `Verbose`, or `Diagnostic` mode at `DiagnosticLevel` `Verbose`. See [Outbound header values](#outbound-header-values) |
| `AdditionalVisibleOutboundHeaders` | not set | `SerilogStepUp__AdditionalVisibleOutboundHeaders__0` | Added to `VisibleOutboundHeaders`, built-in kept unless that is set |
| `TrustForwardedHeaders` | `false` | - | `true`: `ClientIp` from first `X-Forwarded-For` entry (v2 behavior). Only behind your own proxy with `ForwardedHeadersMiddleware` |
| `ClientIpLogging` | `Off` | `SerilogStepUp__ClientIpLogging` | `Off`, `Prefix` or `Full`: how `ClientIp`, `ForwardedFor` and IP headers are logged. See [IP Address Detection](#ip-address-detection) |
| `ClientIpLoggingOnClientError` | `Full` | `SerilogStepUp__ClientIpLoggingOnClientError` | Same values. Mode for 4xx, if higher than `ClientIpLogging` |
| `ClientIpAudit` | `Off` | `SerilogStepUp__ClientIpAudit` | Same values. Audit `SourceIp` |
| `TreatServerErrorStatusAsError` | `true` | - | `false`: status >= 500 with **no** exception logs at Warning, not Error, so no step-up. For a reverse proxy / BFF relaying backend 5xx. Unhandled exceptions stay Error |
| **Hosting** |
| `SetStaticLogger` | `false` | - | `true`: sets static `Log.Logger`, host dispose calls `Log.CloseAndFlush()` (pre-5.0.0 behavior). Default: `Log.Logger` untouched, log via DI `ILogger<T>`. Read once at registration. See [MIGRATION.md](MIGRATION.md#migrating-to-v500) |
| `WriteStartupSummary` | `true` | `SerilogStepUp__WriteStartupSummary` | `false`: startup report drops its `Information` config line, keeps Warnings. See [Generic host and command-line tools](#generic-host-and-command-line-tools) |
| **Service Identification** |
| `ServiceVersion` | `null` | - | Property on every event, if set |
| `ServiceInstanceId` | `null` | - | Property on every event, if set |

### Categories the step-up never raises (`NeverStepUpCategories`)

A step-up exports every unfloored category at `StepUpLevel`. High-volume ones flood. EF Core logs each SQL command at `Information` under `Microsoft.EntityFrameworkCore.Database.Command`: the first error in a DB service would export all SQL for `DurationSeconds`, a cost spike mid-incident, with raw SQL (parameters too under `EnableSensitiveDataLogging`).

`NeverStepUpCategories` pins `SourceContext` prefixes to `BaseLevel` while the switch is raised. `Warning` and `Error` still export, only extra verbosity is withheld. Ordinal match: equal, or followed by `.` (`…Database.Command` covers `…Database.Command.Internal`, not `…Database.CommandBuilder`). Default: the EF command category only.

- No effect in `StepUpMode.AlwaysOn` (never steps up, and locally you want the SQL).
- `StepUpMode.Diagnostic` lifts the pin for its window (see [Diagnostic mode](#diagnostic-mode)).
- The pin gates export only, not the pre-error buffer (on purpose). `FrameworkCategoryDefaults` `Recommended` (default) keeps EF commands out of the buffer anyway (see [Framework category defaults](#framework-category-defaults)). With `None`, an error flush carries the preceding SQL, **unredacted** unless `RedactLogEventProperties` is set: SQL text is an event property, not request metadata (see [Security](#security)). Do not log sensitive values through EF.

Pre-3.1.0 behaviour (step-up raises everything, EF SQL included): empty the list and turn off the framework defaults, which also keep EF SQL at `Warning`:

```json
{ "SerilogStepUp": { "NeverStepUpCategories": [], "FrameworkCategoryDefaults": "None" } }
```

## Category Control

Each category option takes `SourceContext` prefixes and does one thing:

| You want a category to | Option |
|---|---|
| export at `Warning` and above even during a step-up | `CategoryFloors` (`"Category": "Warning"`) |
| keep its `BaseLevel` during a step-up, but still flush before an error | `NeverStepUpCategories` |
| never be flushed by an error in its trace (below `Warning`) | `PreErrorBufferExcludeCategories` |
| always export, at any level, whatever the switch | `AlwaysExportCategories` |
| log errors that do not step the level up | `NeverTriggerCategories` |
| keep its floor during Diagnostic mode | `DiagnosticExemptCategories` |
| stay at the library's defaults for framework noise | `FrameworkCategoryDefaults` (`Recommended`, the default) |

### Category floors

`CategoryFloors` maps a `SourceContext` prefix to a minimum level: export at `max(switch, floor)`. Floors only hide events. One below the switch changes nothing. Use it to quiet a noisy category during step-up.

```json
{
  "SerilogStepUp": {
    "CategoryFloors": {
      "Microsoft.AspNetCore": "Warning",
      "Microsoft.AspNetCore.Hosting.Diagnostics": "Information"
    }
  }
}
```

- Match: equal, or prefix + `.`, ordinal, case-sensitive. Same rule for every category option.
- The longest matching key wins, so a sub-category can sit below its parent.
- Works in every `Mode`, `AlwaysOn` and `Disabled` included. With a `NeverStepUpCategories` pin too, the higher minimum wins.
- A floor above `Warning` fails startup, so an `Error` is never hidden.
- Rejected events are held back. With `EnablePreErrorBuffering`, an `Error` in the same trace exports them once if at or above `StepUpLevel`, else they are dropped (e.g. an exempt floored `Debug` event in Diagnostic mode).
- Diagnostic mode lifts all floors except under `DiagnosticExemptCategories` prefixes (floor of the most specific key). An exempt prefix no `CategoryFloors` key matches fails startup.

### Framework category defaults

`FrameworkCategoryDefaults` (default `Recommended`) floors framework categories whose `Information` events repeat the summary or a span. Below `Warning` they neither export during step-up nor flush on `Error`. A failing request shows app events and the summary, not framework progress lines.

| Prefix | Floor | Flushed on error |
|---|---|---|
| `Microsoft.AspNetCore.Hosting.Diagnostics` | `Warning` | no |
| `Microsoft.AspNetCore.Routing` | `Warning` | no |
| `Microsoft.AspNetCore.Mvc` | `Warning` | no |
| `Microsoft.AspNetCore.Http.HttpResults` | `Warning` | no |
| `Microsoft.AspNetCore.Http.Result` | `Warning` | no |
| `Microsoft.AspNetCore.StaticFiles` | `Warning` | no |
| `Microsoft.AspNetCore.Cors` | `Warning` | yes |
| `System.Net.Http.HttpClient` | `Warning` | no |
| `Polly` | `Warning` | no |
| `Microsoft.EntityFrameworkCore.Database.Command` | `Warning` | no |
| `Microsoft.EntityFrameworkCore.Infrastructure` | `Warning` | no |
| `Npgsql.Command` | `Warning` | no |
| `Yarp.ReverseProxy.Forwarder` | `Warning` | yes |
| `Microsoft.Extensions.Diagnostics.HealthChecks` | none | yes |

- `Warning`, `Error` and `Fatal` export as before.
- Health checks: no floor, but their `Error`/`Fatal` never trigger (as if in `NeverTriggerCategories`). .NET logs each `Unhealthy` result at `Error` on every probe, so one failing check would hold the step-up. Results still export and flush. Only `FrameworkCategoryDefaults` `None` makes them trigger. A `CategoryFloors` entry only adds a floor.
- CORS and the YARP forwarder still flush: their errors explain the failure.
- Unlisted: Authentication, Authorization, Antiforgery, Kestrel, DataProtection, `Microsoft.Hosting.Lifetime`.
- A `CategoryFloors` entry beats the defaults for all it matches, even a longer default prefix, and flushes like any floor (unless in `PreErrorBufferExcludeCategories`). So `"Microsoft": "Warning"` restores the flush for every `Microsoft.*` default.
- `AlwaysOn` skips the defaults. Diagnostic mode lifts them unless a `DiagnosticExemptCategories` entry (may be a default prefix) keeps them.

Each default not flushed on error gets a **root cutoff** (ADR 0049): the root drops its events below `Warning` unbuilt, since nothing could export, hold or trigger on them. `ILogger.IsEnabled` below `Warning` is `false`, and a factory `HttpClient` call costs 0.7 us and 2.6 KB, not 8.0 us and 25 KB. Never stricter than the category options:

- A `CategoryFloors` or `AlwaysExportCategories` key at or above the prefix removes it (`"System.Net.Http.HttpClient": "Verbose"` makes `IsEnabled` true again). A key below, e.g. `System.Net.Http.HttpClient.Keycloak`, uncuts only its own sources.
- No cutoff with `None`, `AlwaysOn`, the `configure` hook of `AddStepUpLogging`, or in Diagnostic mode until it ends.
- `Warning`, `Error` and `Fatal` are never cut.
- A `Serilog:MinimumLevel:Override` entry for the prefix or a parent removes it, the entry governs. One below the prefix governs only its own sources.
- The startup summary lists them (`root cutoffs ...`, or `none`).

Bring one category back, or turn the defaults off:

```json
{
  "SerilogStepUp": {
    "CategoryFloors": {
      "System.Net.Http.HttpClient.Keycloak": "Information"
    }
  }
}
```

```json
{
  "SerilogStepUp": {
    "FrameworkCategoryDefaults": "None"
  }
}
```

```csharp
builder.AddStepUpLogging(o => o.FrameworkCategoryDefaults = FrameworkCategoryPreset.None);
```

A setting, not defaults seeded into `CategoryFloors`: the configuration binder cannot remove dictionary keys or array entries, so appsettings could not clear them. See docs/adr/0029-framework-category-defaults.md.

### Always-export categories

`AlwaysExportCategories` (default empty, blank entries ignored): prefixes exported once, at any level, in any step-up state. A match gets `IsImmediate=true` and the `LogImmediate` path: no step-up gate, never buffered, so a later error in the trace does not export it again. Redacted as usual under `RedactLogEventProperties`. A root `Serilog:MinimumLevel:Override` above its level still drops it before the enricher, and the list cannot bring it back. A `Logging:LogLevel` filter has no effect on it.

```json
{
  "SerilogStepUp": {
    "BaseLevel": "Warning",
    "AlwaysExportCategories": [ "Microsoft.Hosting.Lifetime" ]
  }
}
```

Here the host's "Application started" Information exports although `BaseLevel` is Warning.

### Never-trigger categories

`NeverTriggerCategories` (default `[]`, blank entries ignored): prefixes whose `Error` and `Fatal` never trigger step-up. For a category that logs errors it recovers from, like a retry library, so transient failures do not raise the level service-wide. The error still exports and flushes the held-back events of its trace. With `FrameworkCategoryDefaults` `Recommended`, health check results (`Microsoft.Extensions.Diagnostics.HealthChecks`) never trigger either, unlisted.

```json
{
  "SerilogStepUp": {
    "NeverTriggerCategories": ["Polly"]
  }
}
```

### Diagnostic mode

`Mode: "Diagnostic"` raises verbosity for a fixed window after startup, e.g. to watch a new deployment. Startup only, no runtime API.

```json
{
  "SerilogStepUp": {
    "Mode": "Diagnostic",
    "DiagnosticLevel": "Debug",
    "DiagnosticDurationMinutes": 30
  }
}
```

- The switch sits at `DiagnosticLevel` for `DiagnosticDurationMinutes` (1 to 120), then runs as `Auto` at `BaseLevel`.
- Meanwhile `Trigger()` is a no-op and `IsSteppedUp` is `true`. Errors in the window start no step-up after it.
- All floors are lifted except `DiagnosticExemptCategories` prefixes (see [Category floors](#category-floors)).
- The `NeverStepUpCategories` pin is lifted: by default EF `Database.Command` SQL (with parameters under `EnableSensitiveDataLogging`) exports for the whole window, up to 120 minutes. To quiet it, add `Microsoft.EntityFrameworkCore.Database.Command` to `CategoryFloors` (e.g. `"Warning"`) and to `DiagnosticExemptCategories`.
- Timer: the `TimeProvider` in DI, else `TimeProvider.System`.
- Bypass-logger Warnings at start, `StepUp Diagnostic mode active at {DiagnosticLevel} for {DurationMinutes} min until {ExpiresAt}`, and end, `StepUp Diagnostic mode ended, running as Auto at {BaseLevel}`. A host disposed earlier writes no end Warning.
- A startup Warning if `DiagnosticLevel` is not more verbose than `BaseLevel` (no gain).
- `stepup_diagnostic_active` is 1 during the window, 0 after.
- `CaptureRequestBody=true` captures bodies (still redacted) for the whole window, as capture follows `IsSteppedUp`.

## Security

Three properties to understand before deploying:

### Client IP is only as trustworthy as your proxy configuration

`X-Forwarded-For` is client-supplied and spoofable. Setting `TrustForwardedHeaders:
true` blindly trusts its first entry as `ClientIp`, so any caller can forge the logged IP.
Use it only behind a proxy you fully control. By default `ClientIp` is `HttpContext.Connection.RemoteIpAddress`, no XFF. Behind a reverse proxy, configure ASP.NET Core's [`ForwardedHeadersMiddleware`](https://learn.microsoft.com/aspnet/core/host-and-deploy/proxy-load-balancer) with your known proxies so `Connection.RemoteIpAddress` is the real client, and keep `TrustForwardedHeaders` `false`. Unless `ClientIpLogging` is `Off`, the header is logged as `ForwardedFor` (redacted, masked per entry under `Prefix`).

### Redaction: always-on for request data, opt-in for application logs

`RedactionRegexes` always covers the request path (summary `Path`, the "HTTP ..." event's `RequestPath`, the `LogRequest` span's `http.target`), query strings, route values, headers and bodies. Also path properties of every exported event, summary and buffer flush included: the `RequestPath` the ASP.NET Core hosting scope adds during a request, and the `Path` of `Microsoft.AspNetCore.Hosting.Diagnostics` events. `ExcludePaths` matches the raw path. Message text is **not** scanned: the secret in `logger.LogInformation("token={T}", secret)` stays.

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
  "SerilogStepUp": {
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

## OpenTelemetry Activities & Metrics

### Activities

With `EnableActivityInstrumentation` on (default):
- **Request-level**: `LogRequest`, server span for the whole HTTP request
- **Operation-level**: `TriggerStepUp`, `PerformStepDown`, `FlushBufferedEvents` (internal)
- **Sub-operation**: `ApplyRedaction`, `CaptureRequestBody` (children of LogRequest)

Tags: W3C trace context and semantic conventions:
- `http.scheme`: http/https
- `http.host`: Host header value
- `security.redaction_applied`: whether redaction ran

### Metrics

- `stepup_trigger_total`: step-up triggers
- `stepup_active`: step-up active now (0 or 1)
- `stepup_diagnostic_active`: Diagnostic mode active now (0 or 1). `stepup_active` stays 0 during Diagnostic
- `stepup_duration_seconds`: histogram of step-up window durations
- `request_body_captured_total`: requests with captured body
- `request_redaction_applied_total`: requests with redaction applied
- `buffer_events_total`: events buffered by the pre-error buffer
- `buffer_flushed_events_total`: events flushed due to error
- `buffer_flush_total`: buffer flushes
- `buffer_evicted_contexts_total`: contexts evicted by LRU pressure

## License

MIT © Lukdrasil
