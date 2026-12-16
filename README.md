# Lukdrasil.StepUpLogging

[![NuGet](https://img.shields.io/nuget/v/Lukdrasil.StepUpLogging.svg)](https://www.nuget.org/packages/Lukdrasil.StepUpLogging/)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)

**Dynamic step-up logging for ASP.NET Core with Serilog** - automatically increase log verbosity when errors occur, with minimal performance overhead.

## Features

✅ **Step-up on errors** - Exports `Warning` and above normally; an `Error` raises the level to `Information` for 3 seconds  
✅ **Pre-error buffering** - The events of a failing request that were not exported are flushed with its error  
✅ **Quiet framework logs** - ASP.NET Core, HttpClient, Polly, EF Core and Npgsql progress lines stay at `Warning` by default  
✅ **OpenTelemetry-first** - OTLP export when a collector is configured, optional console (JSON or one-line text) and file sinks  
✅ **OpenTelemetry Activities and metrics** - Spans and counters for step-up, buffering and request logging  
✅ **Request logging** - Request completion events, optional per-request summary and request body capture  
✅ **Sensitive data redaction** - Sensitive headers always, plus regex redaction of paths, query strings, route values and bodies, and optionally of application log properties  
✅ **Fails fast on bad configuration** - Invalid values stop the host with the key named; unknown keys are warned at startup  
✅ **Audit logging** - Optional encrypted, durable audit spool  
✅ **.NET 10.0 and .NET 11.0** - One package ships `lib/net10.0` and `lib/net11.0`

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

`AddStepUpLogging()` replaces the host's logging with Serilog and reads the `SerilogStepUp` configuration
section. Register it after, or instead of, any other `UseSerilog` or `AddSerilog` call: the last Serilog registration
wins, and when another one replaced the StepUp pipeline `UseStepUpRequestLogging()` throws, and so does host startup
in a worker or command-line host (a host that is never started is not checked). That startup check is a hosted
service registered by `AddStepUpLogging()`, so hosted services registered before `AddStepUpLogging()` start first and
run on the replaced pipeline until it throws. Remove a bootstrap logger
(`CreateBootstrapLogger()`) that writes to stdout, or point it elsewhere: it writes plain text before the host is
built, into what may be the JSON console output. `UseStepUpRequestLogging()` writes one completion event per request; call it right after
`builder.Build()`, before `UseStaticFiles`, `UseRouting`, authentication and anything that reads the request
body or ends the request early, because it sees only the requests that reach it. Log through `ILogger<T>`
as usual.

Adding the library to an app that already logs, or upgrading it, with an agent? Give the agent
[docs/agents/upgrade-consumer.md](docs/agents/upgrade-consumer.md): it removes every other log writer and proves
that each record is written once, by the library, with no secret in it.

### 3. Set what your deployment needs

Nothing is required. What you set depends on where the logs go:

| Deployment | Set | Why |
|---|---|---|
| Logs go to an OpenTelemetry collector | `OTEL_EXPORTER_OTLP_ENDPOINT`, and `OTEL_SERVICE_NAME` | The endpoint turns OTLP export on; the service name identifies the app. Aspire sets both. Add `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf` for an HTTP collector and `OTEL_EXPORTER_OTLP_HEADERS` for authentication |
| Logs are read from the console (container stdout) | `SerilogStepUp:EnableConsoleLogging` = `true` | No output is on by default without a collector. Add `ConsoleFormat` = `Text` for one readable line per event instead of JSON |
| The app runs behind a reverse proxy you control | `SerilogStepUp:TrustForwardedHeaders` = `true`, with `ForwardedHeadersMiddleware` | Otherwise `ClientIp` is the proxy's address |
| The app is a reverse proxy or BFF | `SerilogStepUp:TreatServerErrorStatusAsError` = `false` | A 5xx relayed from a backend then does not step the app up |

At startup the library writes one line with what it ended up using, for example
`StepUp logging: Mode Auto, BaseLevel Warning, StepUpLevel Information for 3 s; outputs OTLP http://collector:4317; framework defaults Recommended; request summary off`.
Check it after the first deployment. `outputs none` means no log leaves the process.

### What you get by default

| Behaviour | Default |
|---|---|
| Normal export | `Warning`, `Error` and `Fatal` from every category |
| On an `Error` or `Fatal` | Every category exports `Information` and above for 3 s, except the [framework categories](#framework-category-defaults) kept at `Warning`. Each further error restarts the 3 s, with no upper limit |
| Events before an error | Each request's events at `Information` and above that were not exported are held in memory (100 per request, 1024 requests) and exported with the request's error; otherwise dropped |
| Framework categories | ASP.NET Core hosting, routing, MVC, HTTP results and static files, HttpClient, Polly, EF Core commands and infrastructure, and Npgsql commands export at `Warning` and above even during a step-up, and are not flushed by an error. CORS and the YARP forwarder export at `Warning` but are flushed. Health check results never start a step-up |
| OTLP export | On when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, off otherwise |
| Console and file output | Off |
| Request completion event | One per request at `Information`, `Warning` for 4xx, `Error` for 5xx and unhandled exceptions; exported like any other event, so normally only from `Warning` |
| Per-request summary | Off |
| Outbound request summary | Off |
| Request body capture | Off |
| Excluded paths | `/healthz`, `/metrics`, `/health` |
| Redaction | `Authorization`, `Proxy-Authorization`, `Cookie`, `X-API-Key`, `X-Auth-Token`, `X-Access-Token` and other credential headers always; no regex patterns |
| Client IP | Not logged and not audited: `ClientIp`, `ForwardedFor` and `SourceIp` are left out, and `X-Forwarded-For`, `Forwarded`, `X-Real-IP` and `X-Original-For` are redacted in the logged headers (see [Client IP](#ip-address-detection)) |
| Enrichment | `Application`, `Environment`, `MachineName`, trace and span ids, structured exception details |
| Invalid configuration | The host does not start; the error names each failing key and its value. Unknown keys under `SerilogStepUp` are logged as warnings |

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

Put it in `appsettings.Development.json` so production keeps the defaults.

**Aspire.** Call `AddStepUpLogging()` from `AddServiceDefaults()` after `ConfigureOpenTelemetry()`, and do not also
call `AddSerilog`. When `EnableOtlpExporter` is on, the library adds an OTLP exporter to the tracer and meter providers
only if the app registers none itself (`UseOtlpExporter()` or `AddOtlpExporter()`, before or after
`AddStepUpLogging()`).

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

Options bind from the `SerilogStepUp` section, so `appsettings.json`, `appsettings.{Environment}.json` and
environment variables all work. An environment variable joins the path with `__`
(`SerilogStepUp__DurationSeconds=300`, `SerilogStepUp__ExcludePaths__0=/health`) and wins over the JSON files.
Values set in code win over configuration:

```csharp
builder.AddStepUpLogging(opts =>
{
    opts.Mode = builder.Environment.IsDevelopment() ? StepUpMode.AlwaysOn : StepUpMode.Auto;
});
```

A second callback extends the Serilog configuration. It turns off the optimisation that skips enriching events
nobody exports, so use it only when you need it:

```csharp
builder.AddStepUpLogging(
    opts => opts.StepUpLevel = "Debug",
    (services, lc) => lc.Enrich.WithProperty("Region", "eu-west"));
```

Levels are written as names: `Verbose`, `Debug`, `Information`, `Warning`, `Error`, `Fatal`. A list option you
configure replaces its default list, and `[]` empties it.

These settings have no effect:

- `Logging:LogLevel`: Serilog replaces the `Microsoft.Extensions.Logging` providers and their filters. Use
  `BaseLevel`, `CategoryFloors` and `FrameworkCategoryDefaults`.
- `Serilog:MinimumLevel:Default`: the root logger always runs at `Verbose` so the buffer and the trigger see every
  event. `Serilog:MinimumLevel:Override` entries still apply, but can only make a category quieter: they drop its
  events before the step-up, the buffer and the trigger see them. The startup report warns about each one that hides
  events the library would export. Use `CategoryFloors` instead; a floor cannot go above `Warning`, so keep an
  `Error` or `Fatal` override only for a category whose errors must not be logged.
- `OtlpEndpoint` and other OTLP keys under `SerilogStepUp`: the OTLP settings are the `OTEL_*` environment variables.

### What a change means in production

**Step-up**

| Option | Default | Effect of changing it in production |
|---|---|---|
| `Mode` | `Auto` | `Disabled` never steps up: you keep only `Warning` and above plus the events flushed by an error, at the lowest volume. `AlwaysOn` exports `StepUpLevel` all the time and ignores the framework defaults and `NeverStepUpCategories`: volume grows with traffic, so keep it for development. `Diagnostic` exports `DiagnosticLevel` (`Debug`) for `DiagnosticDurationMinutes` (30, at most 120) after each start, then runs as `Auto`; use it for one deployment while investigating |
| `BaseLevel` | `Warning` | `Information` exports every application `Information` event all the time, a large and steady volume increase. `Error` hides warnings until something fails |
| `StepUpLevel` | `Information` | `Debug` exports `Debug` from every category without a floor during a step-up window, and the buffer then holds `Debug` too, so an incident produces much more data and the buffer uses more memory |
| `DurationSeconds` | `3` | The default keeps the step-up to the requests in flight when the error happens; the failing request's own earlier events come from the pre-error buffer. Longer, such as `180`, also exports `Information` from every request for that long after an error, so the requests that follow an incident have full detail, at a volume cost that grows with traffic. A sustained failure keeps restarting the window either way |
| `MaxContinuousStepUpSeconds` | `0` (no cap) | Set it, at least `DurationSeconds`, when a sustained failure must not keep the detail on for hours. After the cap, triggers are ignored for `StepUpCooldownSeconds` (`300`) |
| `NeverTriggerCategories` | none | Errors from listed categories still export and flush their request, but do not raise the level for everyone. Use it for a dependency that fails often and loudly |

**Noise control**

| Option | Default | Effect of changing it in production |
|---|---|---|
| `FrameworkCategoryDefaults` | `Recommended` | `None` brings back framework `Information` lines (request started and finished, endpoint executing, every HttpClient and SQL call) in every step-up window and in every error flush, typically several lines per request. Dashboards built on those lines need it |
| `CategoryFloors` | none | `"MyApp.Chatty": "Warning"` keeps a category at `Warning` even during a step-up. A floor never goes above `Warning`, so no error is hidden. A key also overrides the framework default it matches |
| `PreErrorBufferExcludeCategories` | none | Listed categories are never flushed by an error, only exported live |
| `AlwaysExportCategories` | none | Listed categories export at every level all the time; volume grows with their traffic |

See [Category Control](#category-control) for how the category options combine.

**Outputs**

| Option | Default | Effect of changing it in production |
|---|---|---|
| `EnableOtlpExporter` | On when `OTEL_EXPORTER_OTLP_ENDPOINT` is set | `true` without the variable exports to `http://localhost:4317`, for a collector sidecar. `false` stops OTLP export even when the variable is set |
| `EnableConsoleLogging` | `false` | `true` writes every exported event to stdout as well. With OTLP on and a platform that also ships stdout, each event is stored twice |
| `ConsoleFormat` | `Json` | `Text` writes one readable line per event with the keyed trace id; log processors that parse JSON from stdout lose the structured properties. OTLP and file output stay structured |
| `ConsoleTraceFormat` | `TraceId` | `Traceparent` writes the `Text` line's trace token as a W3C `traceparent=00-<trace id>-<span id>-<flags>` instead of `TraceId=<trace id>`, for pasting into a trace lookup |
| `ConsoleTextProperties` | `["Jti", "Method", "Path", "StatusCode", "ElapsedMs"]`, with `RequestSummaryDetail` `Minimal` `["jti", "mth", "path", "sc", "ms"]` | Properties written after the message in `Text` format, so identity and the request summary fields stay on the console without OTLP |

The file sink is enabled by the `logFilePath` parameter of `AddStepUpLogging`: daily files, 30 kept.

**Requests**

| Option | Default | Effect of changing it in production |
|---|---|---|
| `AlwaysLogRequestSummary` | `false` | `true` exports one summary per request at `RequestSummaryLevel` whatever the level: an access log whose volume equals your traffic |
| `AlwaysLogOutboundRequestSummary` | `false` | `true` exports one summary per `IHttpClientFactory` call (not the library's audit client or the OTLP exporter), read once at startup: volume grows with every outgoing call |
| `RequestSummaryDetail` | `Full` | `Compact` drops `Protocol`, `Scheme`, `Host` (inbound), content lengths, identity, `EndpointName`, `QueryString`, `RouteParameters`, `ForwardedFor` and `ExceptionType` from both summaries; `Minimal` writes the `Compact` fields under short keys; the rendered message is unchanged |
| `RequestSummaryOnError` | `Keep` | `Omit` leaves out the inbound summary of a failed request (4xx, 5xx, exception) whose completion event is exported, and puts the summary's fields on that event: one line per failed request instead of two |
| `CaptureRequestBody` | `false` | `true` adds POST, PUT and PATCH bodies, up to `MaxBodyCaptureBytes` characters (16384), while stepped up or when the response is 5xx. Bodies can carry personal data: add `RedactionRegexes` for it. Each request body is buffered in memory |
| `ExcludePaths` | `/healthz`, `/metrics`, `/health` | A configured list replaces these, so list them again if you still want them excluded, or set `AdditionalExcludePaths` to add paths and keep the defaults |
| `AdditionalExcludePaths` | none | Added to `ExcludePaths` (to the defaults when `ExcludePaths` is not configured), so `SerilogStepUp__AdditionalExcludePaths__0=/.well-known/*` adds one path without restating the defaults |
| `TrustForwardedHeaders` | `false` | `true` takes `ClientIp` from `X-Forwarded-For`, which any client can forge unless your proxy overwrites it |
| `ClientIpLogging` | `Off` | `Prefix` logs the client prefix (`203.0.113.0/24`, `2001:db8:1234::/48`); `Full` logs the address and the IP headers unchanged, as 8.x did |
| `ClientIpLoggingOnClientError` | `Full` | the mode for a request answered with 400-499, when higher than `ClientIpLogging`; `Off` turns it off |
| `ClientIpAudit` | `Off` | `Prefix` or `Full` writes `SourceIp` on audit events; independent of `ClientIpLogging` |
| `TreatServerErrorStatusAsError` | `true` | `false` logs a 5xx without an exception at `Warning`, so it no longer steps up or flushes. Unhandled exceptions are still `Error` |

**Buffer, redaction and enrichment**

| Option | Default | Effect of changing it in production |
|---|---|---|
| `EnablePreErrorBuffering` | `true` | `false` saves the buffer memory but an error then arrives without the events that led to it |
| `PreErrorBufferSize`, `PreErrorMaxContexts` | `100`, `1024` | The memory bound: at most size × contexts held events. Too small loses the oldest events of a long request or the requests of a busy instance |
| `RedactionRegexes` | none | Each pattern is applied to request paths, query strings, route values, headers and bodies, at a CPU cost per request |
| `RedactLogEventProperties` | `false` | `true` also applies the patterns to the string properties of every exported application event, at a CPU cost per event |
| `RedactionExemptProperties` | `["Jti", "Sid"]` | Listed property names skip the patterns on every event and on the request summary. A secret logged under a listed name is exported in clear; request paths, query strings, headers, route values and bodies are always redacted |
| `ServiceVersion`, `ServiceInstanceId` | none | Added to every event when set |
| `EnrichWithThreadId`, `EnrichWithProcessId`, `EnrichWithCallStack` | `false` | More properties on every event; call stacks are expensive |
| `CaptureScopesOnException` | `true` | `false` stops recording scopes on every thrown exception; events logging an exception then lack the scopes of its throw site |

Every option, with its default, is listed in [Configuration Options](#configuration-options).

### OpenTelemetry environment variables

| Environment variable | Purpose | Default |
|---|---|---|
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Collector endpoint; setting it turns OTLP export on | none (OTLP export off) |
| `OTEL_EXPORTER_OTLP_PROTOCOL` | `grpc` or `http/protobuf` | `grpc` |
| `OTEL_EXPORTER_OTLP_HEADERS` | Headers, `key1=value1,key2=value2` | none |
| `OTEL_EXPORTER_OTLP_TIMEOUT` | Longest wait for one export, in milliseconds | `10000` |
| `OTEL_SERVICE_NAME` | Service name | `unknown_service:<process name>` |
| `OTEL_RESOURCE_ATTRIBUTES` | Resource attributes, `key1=value1,key2=value2` | none |

Keys and values in `OTEL_EXPORTER_OTLP_HEADERS` and `OTEL_RESOURCE_ATTRIBUTES` are **percent-decoded** per the
OpenTelemetry specification, so `Authorization=Basic%20QWxhZGRpbg%3D%3D` reaches the collector as
`Basic QWxhZGRpbg==`. A literal comma inside a value cannot be written in this format.

### Startup report and validation

When the logger is built, the library writes through its own output, whatever the current level:

- One `Information` line with the effective configuration, including the client IP modes for logs, client error requests and audit. The OTLP endpoint is shown as scheme, host and port only.
  `WriteStartupSummary` `false` leaves this line out; the Warnings below are written either way.
- A `Warning` for each key under `SerilogStepUp` that matches no option, such as a misspelled `BaseLvel` or
  `OtlpEndpoint`. The key is ignored.
- A `Warning` for an option set to a value that has no effect: `ConsoleFormat` with `EnableConsoleLogging`
  `false`, or `RedactLogEventProperties` with no `RedactionRegexes`.
- A `Warning` for each `Serilog:MinimumLevel:Override` that hides events the library would export. See
  [Where options are set](#where-options-are-set).
- A `Warning` for each visible outbound header that is also a sensitive header, because it stays masked. See
  [Outbound header values](#outbound-header-values).
- A `Warning` for each `Serilog:WriteTo` entry named `Console` while `EnableConsoleLogging` is `true`, or named
  `OpenTelemetry` while `EnableOtlpExporter` is `true`, because the library already writes there and every event
  would be written twice. Remove the entry.

An invalid value stops the host at startup with an `OptionsValidationException` that names each failing key and
the value it got, for example
`SerilogStepUp:BaseLevel must be a Serilog level name (Verbose, Debug, Information, Warning, Error, Fatal), got 'Warnign'.`

## Request Logging

`UseStepUpRequestLogging()` runs on request logging options of its own, so `Configure<RequestLoggingOptions>` does
not change it. Do not also call Serilog's `UseSerilogRequestLogging()`: it writes a second completion event per
request, with none of the redaction below. The first time the library sees such a foreign completion event, it writes
one Warning that names `UseSerilogRequestLogging` and says to remove it. The event itself is exported or dropped as
before. The library sees the event only when the other middleware writes through the StepUp logger: with
`SetStaticLogger` false (the default) and no `RequestLoggingOptions.Logger`, Serilog.AspNetCore writes to the static
`Log.Logger`, which is not the library's, and no Warning is written.

The `UseStepUpRequestLogging()` middleware enriches each request with detailed context:

### Captured Information

- **RequestPath** - Normalized request path (trailing slashes removed, redacted based on `RedactionRegexes`)
- **QueryString** - Query parameters (redacted based on `RedactionRegexes`)
- **RouteParameters** - Route parameter values (e.g., `{id}`, `{role}`), redacted based on `RedactionRegexes`; a value whose text sits inside a redacted part of the path becomes `[REDACTED]`
- **Headers** - HTTP request headers with automatic redaction of sensitive headers
- **ClientIp** - `Connection.RemoteIpAddress`, or the first `X-Forwarded-For` entry with `TrustForwardedHeaders` (see [Security](#security)), written as `ClientIpLogging` says; left out when unknown or when `ClientIpLogging` is `Off`
- **RequestBody** - POST/PUT/PATCH bodies (when `CaptureRequestBody` is enabled and logging is stepped-up)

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

When "AlwaysLogRequestSummary" is enabled, the middleware emits a single structured summary event at the configured "RequestSummaryLevel" for every completed HTTP request. With "AlwaysLogOutboundRequestSummary" enabled, every call through an `IHttpClientFactory` client gets one too. Both directions share one message template:

```
{Direction} {Method} {Path} {StatusCode} {ElapsedMs} ms {ClientKind} {UserAgent}
```

`Direction` is `Inbound` or `Outbound`. `UserAgent` is always present: the redacted header, or `(none)` when it is missing or blank. A failed outbound call has no status code, so `StatusCode` is left out.

**ClientKind** labels the source by the User-Agent: an ordered, case-insensitive substring table, first match wins. The raw header is classified before it is redacted.

| ClientKind | User-Agent contains |
|---|---|
| `HealthProbe` | `kube-probe/`, `ELB-HealthChecker`, `GoogleHC`, `AlwaysOn` |
| `Bot` | `bot`, `crawler`, `spider`, `Slurp` |
| `Tool` | `curl/`, `Wget/`, `PostmanRuntime/`, `insomnia/` |
| `Library` | `python-requests/`, `Go-http-client/`, `okhttp/`, `Java/`, `axios/`, `node-fetch`, `Apache-HttpClient/` |
| `Browser` | `Mozilla/` (checked last, bots send it too) |
| `Unknown` | anything else |
| `None` | no header |

The User-Agent is client-supplied and spoofable: `ClientKind` is a filtering label, not an identity. `ClientId` carries the identity of an authenticated caller.

**RequestSummaryDetail** (`Full` by default, `Compact` or `Minimal`) chooses the attached fields; the rendered message never changes. `Full` keeps every property the summary had before 6.3.0. `Minimal` writes the `Compact` fields under short keys, the template included (`{dir} {mth} {path} {sc} {ms} ms {ck} {ua}`):

| Key | `dir` | `mth` | `path` | `sc` | `ms` | `ck` | `ua` | `rt` | `ab` | `cid` | `ip` | `jti` | `sid` | `hc` | `host` |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Field | `Direction` | `Method` | `Path` | `StatusCode` | `ElapsedMs` | `ClientKind` | `UserAgent` | `Route` | `Aborted` | `ClientId` | `ClientIp` | `Jti` | `Sid` | `HttpClientName` | `Host` |

`IsRequestSummary` keeps its name. `ConsoleTextProperties` matches by key, so list the short key (`jti`, `sc`, ...) for a `Minimal` summary. The summary is redacted before the short keys apply, so `RedactionExemptProperties` takes the field name (`Jti`, `Sid`). With `Minimal` the `Text` console line writes short keys too (`t`, `l`, `tid` or `tp`, `src`, `msg`, `ex`), and `ConsoleTextProperties` defaults to `["jti", "mth", "path", "sc", "ms"]`:

```text
t=17:13:45.110 l=INF tid=55b5a5163e2d4b008bfa8938d5189c3c msg="Outbound GET /v1/items 200 2.1677 ms Unknown MyApp/1.0" mth=GET path=/v1/items sc=200 ms=2.1677
```

| Inbound field | Compact | Full | Source |
|---|---|---|---|
| `Direction`, `Method`, `Path`, `StatusCode`, `ElapsedMs` | yes | yes | `Inbound`; path trailing slashes normalized and redacted |
| `ClientKind`, `UserAgent` | yes | yes | User-Agent header, redacted; `(none)` when missing |
| `Route` | yes | yes | the matched route template, e.g. `/orders/{id}` |
| `Aborted` | yes | yes | `true` when the client aborted the request; left out otherwise |
| `ClientId` | yes | yes | `azp` claim, else `client_id`; redacted unless listed in `RedactionExemptProperties` |
| `ClientIp` | yes | yes | `Connection.RemoteIpAddress`, or the first `X-Forwarded-For` entry with `TrustForwardedHeaders` (see [Security](#security)), written as `ClientIpLogging` says (on a 4xx, `ClientIpLoggingOnClientError` when higher); left out under `Off` |
| `RemoteIp`, `RemotePort` | yes | yes | the connection address (only with `TrustForwardedHeaders`) and source port; written only when the effective mode is `Full` |
| `Jti` | yes | yes | `jti` claim; not redacted by default (`RedactionExemptProperties`) |
| `Sid` | yes | yes | `sid` claim, else `ClaimTypes.Sid`; not redacted by default (`RedactionExemptProperties`) |
| `Protocol`, `Scheme`, `Host` | | yes | request line; `Host` redacted |
| `RequestContentLength`, `ResponseContentLength` | | yes | when known |
| `IsAuthenticated`, `AuthScheme` | | yes | `User.Identity` |
| `EndpointName` | | yes | `Endpoint.DisplayName` |
| `QueryString`, `RouteParameters` | | yes | redacted |
| `ForwardedFor` | | yes | `X-Forwarded-For`, redacted, untrusted, written as `ClientIpLogging` says; left out under `Off` |

Not logged: `Referer`, `sub`, email and name claims, cookies, `Authorization`.

**RequestSummaryOnError** (`Keep` by default) set to `Omit` writes one line per failed request instead of two. A request that ends with status 400 or above or an unhandled exception gets no summary when its completion event is exported; the completion event carries the summary's fields instead, at `RequestSummaryDetail`, under the same keys the summary uses. When the completion event is not exported (a 4xx `Warning` under `BaseLevel` `Error`, say), the summary is written as usual, so every request keeps at least one line. A 2xx always writes its summary. See ADR 0043.

Summary events are marked with the "IsRequestSummary" property and are processed by the library's BypassSink so they are exported independently of the StepUp level switch (base Warning) and the normal step-up flow.

### Outbound request summary

`AlwaysLogOutboundRequestSummary` = `true` adds a handler, outermost, to every `IHttpClientFactory` client, so a call retried by a resilience handler is summarized once with its final status. It writes through the same bypass logger at `RequestSummaryLevel` and follows `RequestSummaryDetail`. A failing call is rethrown unchanged.

| Outbound field | Compact | Full | Source |
|---|---|---|---|
| `Direction`, `Method`, `Path`, `StatusCode`, `ElapsedMs` | yes | yes | `Outbound`; path without query string, redacted; no `StatusCode` on failure |
| `ClientKind`, `UserAgent` | yes | yes | outgoing header; `(none)` when missing (the .NET default) |
| `HttpClientName` | yes | yes | factory client name; `(default)` for the unnamed client |
| `Host` | yes | yes | host and port of the request URI, redacted |
| `Protocol` | | yes | response HTTP version |
| `RequestContentLength`, `ResponseContentLength` | | yes | when the content headers know it |
| `ExceptionType` | | yes | full type name of the exception of a failed call |

Never summarized, so an export does not cause another export: the library's audit client `Lukdrasil.StepUpLogging.Audit` and the OpenTelemetry OTLP exporter clients `OtlpTraceExporter`, `OtlpMetricExporter` and `OtlpLogExporter`. An `HttpClient` created with `new HttpClient()` is not covered, and outbound summaries carry no `Jti` or `Sid`. The option is read once at registration. See docs/adr/0032-request-summary-direction-detail-outbound.md.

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

The request-completion event's level is what trips the step-up and flushes the pre-error buffer,
so it is deliberately narrow:

| Outcome | Level |
|---|---|
| Excluded path (`ExcludePaths`, `AdditionalExcludePaths`) | Verbose |
| Client aborted the connection (closed tab, reload, dropped connection) | Information |
| Unhandled exception | Error |
| Status >= 500, no exception | Error, or Warning when `TreatServerErrorStatusAsError` is `false` |
| Status >= 400 | Warning |
| Otherwise | Information |

An aborted request is logged at Information rather than Error because a disconnect is not an
application failure — otherwise any caller, on an anonymous route included, could flush the buffer
and step the instance up just by disconnecting. A genuine exception on a request the client also
aborted is still Error.

Behind a reverse proxy or BFF, set `TreatServerErrorStatusAsError` to `false`: a 5xx relayed from a
backend then logs at Warning and stays out of the trigger path, while your own unhandled exceptions
still log at Error.

### IP Address Detection

`ClientIpLogging` (logs) and `ClientIpAudit` (audit `SourceIp`) decide whether the client address is written (ADR 0042):

| Mode | Written |
|---|---|
| `Off` (default) | Nothing. `ClientIp`, `ForwardedFor` and `SourceIp` are left out, and the IP headers are redacted in the logged `Headers` |
| `Prefix` | The client prefix: /24 for IPv4, /48 for IPv6, an IPv4-mapped address as IPv4. `ForwardedFor` is masked per entry. A value that does not parse is left out. The IP headers are redacted in the logged `Headers` |
| `Full` | The address unchanged, as 8.x did, plus `RemotePort` (and `RemoteIp` with `TrustForwardedHeaders`) |

A request answered with 400-499 uses `ClientIpLoggingOnClientError` (default `Full`) when it is higher than `ClientIpLogging`, so the logs of a likely attack carry the caller's full address and port (ADR 0044). Set it to `Off` to log 4xx requests like any other.

The library only changes what it logs. Request headers reach your app and downstream services unchanged. See [CONFIGURATION.md](CONFIGURATION.md) for every option.

Which address is used: the library takes `ClientIp` from `HttpContext.Connection.RemoteIpAddress` and
**does not** trust the `X-Forwarded-For` (XFF) header, because that header is client-supplied
and spoofable. When XFF is present and `ClientIpLogging` is not `Off`, its value is logged separately as
`ForwardedFor` (redacted) for diagnostics.

1. **Default (`TrustForwardedHeaders: false`)** - `ClientIp` = `Connection.RemoteIpAddress`; XFF is ignored for `ClientIp` but surfaced as `ForwardedFor` unless `ClientIpLogging` is `Off`.
2. **`TrustForwardedHeaders: true`** - `ClientIp` = first `X-Forwarded-For` entry when present (v2 behavior). Only enable this behind a reverse proxy you control **and** with `ForwardedHeadersMiddleware` configured. See [Security](#security).
3. **Graceful degradation** - Omits `ClientIp` if detection fails.

To customise where summaries are written, provide a dedicated summary logger in DI when calling AddStepUpLogging, or configure the default sinks; the library enforces a single DI-managed summary logger to avoid unmanaged CreateLogger instances.


### Sensitive Header Redaction

Built-in sensitive headers, masked in inbound request logs and in the header logs of `IHttpClientFactory` clients:
- `Authorization`
- `Cookie`
- `Set-Cookie`
- `X-API-Key`
- `X-Auth-Token`
- `X-Access-Token`
- `Authorization-Token`
- `Proxy-Authorization`
- `Proxy-Authenticate`
- `Authentication-Info`
- `X-Amz-Security-Token`
- `Sec-WebSocket-Key`

Add custom sensitive headers via configuration:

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

The values of these query parameters are masked as `[REDACTED]`, name kept, in every query the library logs for an
inbound request (the completion event `QueryString`, the request summary and the ASP.NET Core hosting events'
`QueryString`), with or without `RedactionRegexes`:
`password`, `passwd`, `pwd`, `secret`, `client_secret`, `token`, `access_token`, `refresh_token`, `id_token`, `api_key`, `apikey`, `code`, `sig`, `signature`, `X-Amz-Signature`, `X-Amz-Credential`, `X-Amz-Security-Token`. Names match decoded, ignoring case, and a repeated parameter is masked each time, so
`?password=x&Token=y&q=ok` is logged as `?password=[REDACTED]&Token=[REDACTED]&q=ok`. `RedactionRegexes` still apply
afterwards.

`AdditionalSensitiveQueryParameters` adds names to the list. `SensitiveQueryParameters` replaces it, for example to
log `code` in an app where it is not an OAuth authorization code. A blank entry in either option fails startup.

```json
{
  "SerilogStepUp": {
    "AdditionalSensitiveQueryParameters": [ "otp" ]
  }
}
```

### Outbound header values

Since .NET 9 an `IHttpClientFactory` client logs every header value in its header Trace events (EventId 102 and 103)
as `*`. The library shows the values of the visible outbound headers on every client and keeps every other value `*`
(ADR 0048). The built-in list is `User-Agent`, `Accept`, `Content-Type`, `Content-Length`, `traceparent`,
`X-Request-Id`, `X-Correlation-Id`, `Request-Id`, `Date`, `Allow`, `Retry-After`, `RateLimit`, `RateLimit-Policy`,
`X-RateLimit-Limit`, `X-RateLimit-Remaining`, `X-RateLimit-Reset`, `Server` and `Via`.

```json
{
  "SerilogStepUp": {
    "AdditionalVisibleOutboundHeaders": [ "x-ms-request-id", "WWW-Authenticate" ]
  }
}
```

- `VisibleOutboundHeaders` replaces the list, and `[]` masks every value, as before 10.2.0.
  `AdditionalVisibleOutboundHeaders` adds to it. Names match ignoring case.
- A client's own `RedactLoggedHeaders` replaces the library default for that client. Your own
  `ConfigureHttpClientDefaults(b => b.RedactLoggedHeaders(...))` wins only when registered after `AddStepUpLogging`.
- The sensitive headers above, and the client IP headers unless `ClientIpLogging` is `Full`, stay `*` on every client.
- The audit client and the OTLP exporter clients log every value as `*`.
- A visible value is logged as it is. `RedactionRegexes` apply to it only when `RedactLogEventProperties` is on.
- The events are `Trace` events of `System.Net.Http.HttpClient`, floored at `Warning` by the
  [framework defaults](#framework-category-defaults). They are exported only when a `CategoryFloors` entry or
  Diagnostic mode lowers that floor and the level is at `Verbose`, for example a
  `"System.Net.Http.HttpClient": "Verbose"` floor with `StepUpLevel` `Verbose`, or `Diagnostic` mode with
  `DiagnosticLevel` `Verbose`.

## OpenTelemetry Activities & Instrumentation

StepUpLogging automatically instruments your requests with OpenTelemetry `Activity` objects for distributed tracing. This feature is **enabled by default** but can be disabled if needed.

### Activity Instrumentation Points

The library creates activities at these key points:

| Activity | Type | Description | Triggered |
|----------|------|-------------|----------|
| `LogRequest` | `Server` | Request processing span | Every HTTP request |
| `TriggerStepUp` | `Internal` | Step-up event triggered | When error detected |
| `PerformStepDown` | `Internal` | Step-down event executed | When duration expires |
| `ApplyRedaction` | `Internal` | Sensitive data redaction | Per redaction pattern |
| `CaptureRequestBody` | `Internal` | Request body capture | When step-up active |
| `FlushBufferedEvents` | `Internal` | Pre-error buffer flush | When error occurs |

### Enable/Disable Activities

**Enabled by default** - Activities are created automatically when OTEL is registered:

```json
{
  "SerilogStepUp": {
    "EnableActivityInstrumentation": true
  }
}
```

**Disable if needed** (opt-out):

```csharp
builder.AddStepUpLogging(opts =>
{
    opts.EnableActivityInstrumentation = false;  // Disable activity creation
});
```

### Zero Overhead When OTEL Not Registered

When OpenTelemetry is not registered in the service container:
- Activities are created but not propagated
- No performance overhead (activities are internal)
- Enable/disable flag has no effect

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

Add endpoints to manually trigger step-up or check status:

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

`CurrentLevel` is the minimum level the step-up sinks export at now. The controller is created by `AddStepUpLogging`; resolve it from the container.

## Pre-Error Buffering

**Pre-error buffering** automatically captures recent log events in memory per request/activity and flushes them when an error occurs. This provides context around the error without increasing log verbosity in normal operation.

### How It Works

1. **Buffering phase**: Non-error logs at or above the resolved `StepUpLevel` are stored in a ring buffer per OpenTelemetry trace ID (one buffer per request); events below `StepUpLevel` are never buffered. Set `StepUpLevel` to `"Verbose"` to buffer everything.
2. **Flush trigger**: When an `Error` or `Fatal` log is emitted, the buffer flushes all captured events from that request to the output
3. **Memory management**: Uses LRU eviction to prevent unbounded memory growth (configurable limits on buffer size and active contexts)
4. **Exactly once**: Only held-back events are buffered, meaning events the step-up gate did not export. An event is exported at most once: either immediately at the current level, or by the flush when an error follows. Events from `NeverStepUpCategories` are still held back and flushed on an error.
5. **Shutdown**: Held-back events still in the buffer when the application shuts down without an error are dropped, not exported.
6. **Excluded categories**: Events below `Warning` from a `PreErrorBufferExcludeCategories` prefix are never held, so an error does not export them. Other categories of the same trace still flush.
7. **Framework categories**: With `FrameworkCategoryDefaults` `Recommended` (the default), framework categories such as Hosting, Routing, `HttpClient` and EF Core commands are not held below `Warning` either (see [Framework category defaults](#framework-category-defaults)).

### Configuration

**Enable via appsettings.json:**

```json
{
  "SerilogStepUp": {
    "EnablePreErrorBuffering": true,
    "PreErrorBufferSize": 100,
    "PreErrorMaxContexts": 1024
  }
}
```

| Option | Default | Description |
|--------|---------|-------------|
| `EnablePreErrorBuffering` | `true` | Enable/disable pre-error buffering |
| `PreErrorBufferSize` | `100` | Max events to retain per request before oldest are dropped |
| `PreErrorMaxContexts` | `1024` | Max concurrent request contexts to track; older ones are evicted |
| `PreErrorBufferExcludeCategories` | `[]` | `SourceContext` prefixes whose events below `Warning` are never buffered (see below) |

**Keep framework categories out of the flush:**

`PreErrorBufferExcludeCategories` lists `SourceContext` prefixes whose events below `Warning` the
buffer never holds, so an error in their trace does not export them. Use it to keep framework
categories at `Warning` in `Auto` mode even when a trace fails. Matching follows the same prefix rule
as `NeverStepUpCategories`, and blank entries are ignored.

```json
{
  "SerilogStepUp": {
    "PreErrorBufferExcludeCategories": [ "Microsoft.AspNetCore.Routing", "Microsoft.AspNetCore.Hosting", "Polly" ]
  }
}
```

- Only the buffer is filtered. An event the current level or a `CategoryFloors` floor lets through
  is still exported, so Diagnostic mode still exports these categories at `DiagnosticLevel`.
- A listed category's `Warning` events are still held and flushed, for example at `BaseLevel` `Error`.
- Application categories in the same trace still flush.

**Enable programmatically:**

```csharp
builder.AddStepUpLogging(opts =>
{
    opts.EnablePreErrorBuffering = true;
    opts.PreErrorBufferSize = 200;      // Capture more events per request
    opts.PreErrorMaxContexts = 512;     // Fewer concurrent requests in memory
});
```

### Benefits

- **Diagnostics**: See what happened before an error (request headers, SQL queries, business logic) without enabling debug logging for all requests
- **Production-safe**: Buffering is per-request; no global state that could consume unbounded memory
- **Configurable**: Tune buffer size and context limits based on your memory budget and traffic patterns
- **Automatic**: No code changes needed; works transparently in the logging pipeline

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

All `Debug`/`Information` events are buffered internally; when the error occurs, they are flushed to provide diagnostic context.

## Immediate Logging

Sometimes you need a log event to **always export** regardless of the current step-up level — for example, a security audit entry, a billing event, or a key lifecycle marker. Use the `LogImmediate*` extension methods or `BeginImmediateScope` for this.

Immediate events bypass the step-up `LoggingLevelSwitch` and go directly to the configured sinks. They are also excluded from the pre-error ring buffer, so they are never duplicated when a buffer flush occurs.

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

Use `BeginImmediateScope` when multiple log events inside a block should all export immediately:

```csharp
using (logger.BeginImmediateScope())
{
    logger.LogInformation("Step 1 complete");
    logger.LogInformation("Step 2 complete");
    logger.LogWarning("Step 3 skipped");
}
```

### When to Use

| Scenario | Recommended approach |
|---|---|
| Single critical event | `LogImmediateError` / `LogImmediateWarning` |
| Block of related events that must all export | `BeginImmediateScope` |
| Normal diagnostic logs (visible only when stepped up) | Standard `logger.Log*` |

### Metrics

Immediate-routed events are tracked by the `StepUpLogging.Immediate` meter:

- `immediate_processed_total` — number of events forwarded via `BypassSink`

## Audit Logging

Audit trails answer "who did what, to what, and with what outcome?" in response to regulatory investigations and security incidents. StepUpLogging provides facilities to emit audit records to your own durable store, guaranteeing they are never dropped by step-up gating.

### Setup

Implement `IAuditEventSink` over your durable store — see [Example Production Sink](#example-production-sink) for a database-backed one — and wire it via `AddAuditLogging`:

```csharp
using Lukdrasil.StepUpLogging;

// In Program.cs — DbAuditSink is the sink from "Example Production Sink" below
builder.AddStepUpLogging();  // Required: audit uses its client-IP rules
builder.AddAuditLogging<DbAuditSink>();
```

The sink must write somewhere the records survive: audit records that go to memory or to nowhere are worse than no audit at all, because they are relied upon. The package ships no `IAuditEventSink` implementation for exactly that reason.

**`AddAuditLogging` requires `AddStepUpLogging`** — audit logging derives client IP via the same `TrustForwardedHeaders` policy as request logging. Both calls are registration-only, so their order does not matter; what matters is that `AddStepUpLogging` is called at all. If it is not, **the host refuses to start** with a message naming both methods — the app never serves a request that should have been audited.

To disable audit logging in an environment (e.g., development), simply do not call `AddAuditLogging`. There is no configuration flag:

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

Here the order is already cancelled when `AuditAsync` runs, so an exception from it cannot undo the cancellation. If
an operation without an audit record must not succeed, make both calls inside one transaction and commit after the
audit write.

### Understanding the Companion Log

The optional `log` parameter lets you emit a log event alongside the audit record:

- **The companion log is written exactly as given** — its message-template text is never touched, and its property values are redacted only if you set `RedactLogEventProperties`, the same as every other application log the library emits. Whatever redaction you see on the audit record's library-filled fields comes from the library's extraction logic, not from redacting the template itself.
- **Only use the log for a summary.** Put identifiers (order ID, user ID) and structured context (outcome, reason) in the audit `Action`, required fields, and `Data`. Put the human-readable narrative in the log. Example:
  ```csharp
  var evt = AuditEvent.Failure("user.login", userId, "user") with
  {
      Data = new Dictionary<string, object?> { { "attempt", 3 } }
  };
  
  await audit.AuditAsync(evt, log =>
      log.LogWarning("User login failed after {Attempts} attempts", 3)
  );
  ```
  The audit record carries the count (3) as structured data in the consumer's store; the log carries the narrative (failed after N attempts) in telemetry where it helps operators understand the incident.

### What the Sink Receives

Every `AuditEvent` has:

- **Caller-supplied, required:** `Action` (string, e.g., `"order.cancel"`), `ActorId`, `ActorType` (the kind of actor `ActorId` identifies, e.g. `"user"`, `"service"`, `"api-key"` — required, with no default, so a call site cannot pass off a guessed actor kind as fact), `Outcome` (Success/Failure/Denied).
- **Caller-supplied, optional:** `TargetType`, `TargetId`, `Reason`, `Data`, `OldValues`, `NewValues` (state before/after the action, like `Data` never redacted — supply only the fields that changed, not a whole entity), `OnBehalfOfId`, `TenantId`.
- **Library-filled:** `EventId` (a UUIDv7 stamped on every call; a caller-set value is overwritten — this is the field a retrying or spooling sink deduplicates on), `TimestampUtc` (UTC), `TraceId`, `SpanId` (from OpenTelemetry), `SourceIp` (redacted on only one of its two branches — see below), `UserAgent` (always redacted; see [Security](#security)).

`SourceIp` is written only when `ClientIpAudit` is `Prefix` or `Full` (default `Off`). It is redacted asymmetrically, by where the address came from: an address read from `X-Forwarded-For` (only when `TrustForwardedHeaders = true`) is client-supplied and goes through redaction, while an address read from the connection is supplied by the network layer, cannot be forged, and reaches your sink bare. This is the same client-IP rule request logging uses (ADR 0008), reused rather than restated.

The library does **not** copy the `Data` dictionary — if your sink buffers the event and your code mutates the dictionary afterwards, the audit record sees the mutations. Pass a snapshot if you need to mutate it: `Data = new Dictionary<string, object?>(myDict)`.

### Metrics and Alerting

The audit meter `StepUpLogging.Audit` provides:
- `audit_events_total{outcome}` — count of records written, grouped by outcome (Success, Failure, Denied). Moves only for a `Stored` write.
- `audit_events_dropped_total{outcome}` — count of records a sink deliberately discarded (returned `AuditWriteResult.Dropped`), e.g. under back-pressure. No companion log is written for these, and `audit_events_total` does not move. A full encrypted spool counts here too, even though `AuditAsync` then throws by default.
- `audit_write_failures_total` — count of sink writes that threw.

**Zero audit events over a period is itself an alarm** — it indicates your audit stopped working. Query for the *rate* of `audit_events_total` over a rolling window:

```promql
# Alert if no audit events in the last hour
rate(audit_events_total[1h]) == 0
```

**A nonzero drop rate is an alarm in its own right, separate from the one above** — it means a sink is discarding records on purpose, and `audit_events_total` never moves for a dropped write, so the alarm above reads healthy the whole time it happens:

```promql
# Alert if any audit events are being deliberately dropped
audit_events_dropped_total > 0
```

### Example Production Sink

This example writes to Entity Framework Core with transactional consistency:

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

**Note:** This is a working example, not a shipped type. The package deliberately ships no `IAuditEventSink` implementation — the one you implement is yours, suited to your store and transaction model.

### Testing Your Audit Trail

Because nothing in the package writes audit records for you, the assertion that they *are* written is yours to make. In tests, substitute an in-memory test double for the production sink and assert on what it recorded:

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

Skip the `RemoveAll` and `AddAuditLogging<RecordingAuditSink>` throws `InvalidOperationException`,
naming both sinks: *"AddAuditLogging\<RecordingAuditSink\> failed: DbAuditSink is already
registered as the IAuditEventSink... call services.RemoveAll\<IAuditEventSink\>() before
registering the test sink."*

Cover the failure path too: a sink that throws must abort the business operation (exceptions propagate unchanged), and an operation that was denied must still leave a `Denied` record.

## Encrypted Spool Audit Sink

`EncryptedSpoolAuditSink` ships inside this same package — no separate install. It is a durable,
at-least-once `IAuditEventSink`: every audited write is encrypted, written to a local write-ahead
spool, and delivered to a receiver you configure, one `POST` per record by default (or a batch of
them, see `DeliveryBatchSize`). A crash between "the
receiver accepted it" and "the spool file was deleted" resends the record on the next drain cycle,
so **your receiver must deduplicate on `EventId`** — delivery is at-least-once, not exactly-once.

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

Do not call `AddAuditLogging` yourself for this sink — `AddEncryptedSpoolAuditSink` does that
internally, alongside registering the drain worker as a hosted service and a combined health
check. There is no `Enabled` flag: not calling this method is how the sink stays off. A required
option left unset is a host that refuses to start, naming it. Whatever credentials the endpoint
needs (a bearer token, a client certificate) go on the delivery `HttpClient` via
`options.ConfigureProducerCredentials`, not on the port and not in `EncryptedSpoolOptions` as a
key — the drain worker sends what that client is set up to send and never inspects it.

The drain worker is the only retrying layer on the delivery path. `AddEncryptedSpoolAuditSink`
removes every resilience handler registered on the delivery `HttpClient` before it, including one
inherited from `ConfigureHttpClientDefaults(h => h.AddStandardResilienceHandler())`, so the audit
POST is never retried behind the worker's back and `DeliveryTimeout` is the only timeout. To add a
custom handler to that client, register it after `AddEncryptedSpoolAuditSink`.

### Options

`EncryptedSpoolOptions` is set in the `AddEncryptedSpoolAuditSink` lambda; unlike
`StepUpLoggingOptions`, it is not bound from `appsettings.json`.

| Option | Default | What it does |
|---|---|---|
| `SpoolDirectory` | *required* | Where spooled records are kept, one file per record. Must outlive the process. |
| `EndpointBaseUrl` | *required* | Absolute base URL of the audit endpoint; records are posted to `{EndpointBaseUrl}/audit`. |
| `ModuleName` | *required* | Name of the producing module, carried inside the encrypted payload. |
| `Version` | *required* | Version of the producing module, alongside `ModuleName`. |
| `MaxPayloadBytes` | 64 KB | Largest serialized record accepted. Over it, `AuditAsync` throws at the call site — nothing is encrypted or spooled. |
| `SpoolMaxBytes` | 256 MB | Spool size cap. Reaching either this or `SpoolMaxEntries` starts dropping new records. |
| `SpoolMaxEntries` | 100 000 | Spool record-count cap. |
| `FullSpoolBehavior` | `Throw` | What the call site sees when a full spool drops its record: `Throw` throws `AuditRecordDroppedException`, `Drop` returns normally. See [When the spool is full](#when-the-spool-is-full). |
| `SpoolFullRecheckInterval` | 1 s | How often a spool found full is measured against the disk again (a refused write costs no directory scan in between), and the window in which dropped records are logged as one Critical summary instead of one line each. Must be greater than zero. |
| `DrainInterval` | 5 s | How often the drain worker looks for records, and the first wait it backs off from. |
| `MaxDrainBackoff` | 5 min | Ceiling the wait doubles up to while the endpoint keeps failing. |
| `DeliveryBatchSize` | 1 | Most records delivered in one request, 1 to 1024. At 1 each record goes to `{EndpointBaseUrl}/audit`. Above 1, a run of records goes as one JSON array to `{EndpointBaseUrl}/audit/batch`, which your receiver must implement first (see [Delivery contract](#delivery-contract)). |
| `DeliveryTimeout` | 30 s | Timeout for one delivery attempt — a whole batch, when batching. A timeout is transient — retried, never dead-lettered. |
| `ShutdownDrainTimeout` | 5 s | How long a stopping host waits for the drain worker. Nothing is lost when it runs out; the next start delivers. |
| `UnreadableRetryLimit` | 10 | Drain cycles a spool file may fail to even be opened before it is dead-lettered as unreadable. |
| `OldestRecordMaxAge` | none (signal off) | How old the oldest spooled record may get before the health check reports `OldestRecordStatus`. Must be greater than zero when set. See [Health check](#health-check). |
| `OldestRecordStatus` | `Degraded` | The status reported once the oldest record is older than `OldestRecordMaxAge`. |
| `SpoolWarnStatus`, `SpoolFullStatus`, `UnreachableStatus` | see [Health check](#health-check) | The statuses the health check reports. |
| `ConfigureProducerCredentials` | none | Sets credentials on the delivery `HttpClient`, as above. |

### When the spool is full

A spool at its cap cannot store new records. Both `AuditAsync` overloads then throw
`AuditRecordDroppedException`, which carries the record's `EventId`, so an operation without an audit record
does not succeed unnoticed (ADR 0046). Each dropped record is reported at Critical and counted on
`audit_events_dropped_total` and `audit_spool_rejected_full_total`, not on `audit_write_failures_total`, and
no companion log is written.

The exception knows nothing of HTTP, so map it yourself:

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

Audit before you commit the operation, or inside its transaction: an exception after the commit cannot undo
it. While the spool is full, every audited operation fails; the next one after the drain frees room succeeds.
Size `SpoolMaxBytes` and `SpoolMaxEntries` for the longest endpoint outage you want to ride out, and alert on
the health check, which by default reports `Unhealthy` from half the cap.

If your application must keep working through such an outage and you accept operations without an audit
record, turn the exception off. `AuditAsync` then returns normally; the log and the metrics stay the same:

```csharp
builder.AddEncryptedSpoolAuditSink(options =>
{
    // ... the required options
    options.FullSpoolBehavior = FullSpoolBehavior.Drop;
});
```

### The encryption port

The sink never sees a key. It hands the serialized record to `IAuditPayloadEncryptor`, which your
application implements and registers:

```csharp
public interface IAuditPayloadEncryptor
{
    ValueTask<byte[]> EncryptAsync(ReadOnlyMemory<byte> payload);
}
```

Your implementation owns **all** cryptography — algorithm, key material, and key custody
(acquisition, caching, rotation). The sink treats the returned bytes as opaque: it spools and
delivers them as-is, never interpreting either side of the call. Register it as a **singleton**,
and make it **thread-safe** — the sink that calls it is itself a singleton, calling `EncryptAsync`
concurrently from every in-flight audit write; unsynchronized shared state (a cached key, a
counter-derived nonce) breaks confidentiality for the whole archive, not just the affected
records. An exception thrown here propagates unchanged out of `AuditAsync` — it is never turned
into a dropped record.

### Delivery contract

The drain worker posts the spooled bytes unchanged as `application/json; charset=utf-8`: one envelope
per request to `{EndpointBaseUrl}/audit`, or, with `DeliveryBatchSize` above 1, up to that many as one
JSON array to `{EndpointBaseUrl}/audit/batch` (a run of one still goes to `/audit`). It reads the
response:

| Response | Meaning | Outcome |
|---|---|---|
| `2xx` | The receiver durably stored the record (for a batch: every record in it) | Deleted from the spool |
| `400`, `409`, `413`, `415`, `422` | The record itself is defective — malformed, conflicting, oversized, wrongly typed, or unprocessable | Moved to `dead-letter/`, logged Critical, never retried. For a batch, it says one record is defective, not which: the batch is redelivered record by record to `/audit`, and only the record rejected on its own is dead-lettered |
| Anything else (`3xx`, `401`/`403`/`404`/`405`/`407`, `408`, `429`, `5xx`, a network failure, a timeout) | The receiver could not take the record right now, or the failure says nothing about the record itself | Retried with backoff |

The status code is the whole contract: the worker reads nothing else from the response, not even a
problem+json body. So when a record names a key the receiver does not know, the status code is how the
receiver says which kind of unknown it is: answer `503` while the keys are not loaded yet (a cold start,
a key store that is still syncing), and the record waits and is retried; answer `422` when the key is
gone for good, and the record is dead-lettered. A `404` or a `401` for an unknown key would be retried
for ever, and a `400` would dead-letter a record that a key loaded a minute later could have stored.

A batch is one delivery: the receiver must store it whole or reject it whole, so that a `2xx` is true
of every record in it, and must still deduplicate on `EventId`. Anything transient resends the whole
batch.

A `413` (or any other permanent rejection) on a batch makes the worker fall back to per-record delivery
for that batch, every cycle it is retried, so keep `DeliveryBatchSize` small enough that a full batch
fits the receiver's request body limit.

`dead-letter/` is a sibling directory of the spool, and nothing in this package ever deletes from
it: it is the permanent evidence that a record never reached the audit store, and clearing it is a
manual, investigated action. A record reaches it by three routes, not only the table above: a
permanent rejection from the receiver, a spool file that cannot even be parsed as an envelope, or
one that still cannot be read from disk after `UnreadableRetryLimit` attempts — the last two never
contact the endpoint at all. All three flip the health check to `Unhealthy`, and the
`audit_spool_dead_lettered_total` counter tells them apart by its `reason` tag (see [Metrics](#metrics)).

### Health check

One combined health check (registered under the `audit` tag) reports the worst of five conditions:

| Condition | Status | Configurable via |
|---|---|---|
| Spool at ≥ 50% of cap (writes still succeed) | `SpoolWarnStatus` (default `Unhealthy`) | `EncryptedSpoolOptions.SpoolWarnStatus` |
| Spool at 100% of cap (new records are being dropped) | `SpoolFullStatus` (default `Unhealthy`) | `EncryptedSpoolOptions.SpoolFullStatus` |
| `dead-letter/` holds any record | `Unhealthy`, not configurable | — |
| Three delivery attempts in a row have failed (the run ends on the first that gets through) | `UnreachableStatus` (default `Degraded`) | `EncryptedSpoolOptions.UnreachableStatus` — the count of three is fixed |
| The oldest spooled record has waited longer than `OldestRecordMaxAge` (delivery is stuck behind it, whatever the cause; off unless the option is set) | `OldestRecordStatus` (default `Degraded`) | `EncryptedSpoolOptions.OldestRecordMaxAge`, `EncryptedSpoolOptions.OldestRecordStatus` |

### Metrics

Under the same `StepUpLogging.Audit` meter as the rest of audit logging:

- `audit_spool_depth` — records currently held in the spool.
- `audit_spool_bytes` — bytes currently held in the spool.
- `audit_spool_oldest_age_seconds` — age in whole seconds of the oldest record the drain worker is waiting on, 0 when the spool is empty. It keeps growing while delivery is stuck behind one record, however empty the spool still is: alert on it rather than on depth.
- `audit_spool_rejected_full_total` — records dropped because the spool was at its cap.
- `audit_spool_drained_total` — records the endpoint confirmed it stored.
- `audit_spool_drain_failures_total` — delivery attempts, unreadable spool files, and drain-cycle faults that did not get a record through (retried, not lost); it can move while the endpoint itself is perfectly healthy, e.g. one spool file the worker cannot yet open.
- `audit_spool_dead_lettered_total` — records moved to `dead-letter/`, tagged `reason`: `rejected` (the receiver refused it), `corrupt` (the spool file does not parse) or `unreadable` (the file could not be read within `UnreadableRetryLimit`).
- `audit_encryption_failures_total` — `IAuditPayloadEncryptor` calls that threw (the exception still propagates; this only counts that it happened).

### Logs and traces

A record whose delivery attempt failed is a stuck record. When the drain worker finally delivers it, it logs one Information entry:

```
Audit record {SpoolFile} was delivered after {FailedAttempts} failed attempts and removed from the spool; {SpooledRecords} records remain spooled.
```

A record delivered on its first attempt logs nothing. The closing entry shares one TraceId with the record's retry Warnings and, if it is dead-lettered instead, its Critical, so a log search on that TraceId shows the record's whole story. In a batch, every record of a failed batch joins the head's trace unless it already has its own.

- With `BaseLevel` at `Warning`, the Information entry is not exported by default. Add `Lukdrasil.StepUpLogging.Audit.EncryptedSpool.DrainWorker` to `AlwaysExportCategories` to see it. The pre-error buffer holds entries in a record trace and flushes them per record trace like any traced event; `AlwaysExportCategories` also keeps them out of the buffer and exports them at once.
- The spans of that trace (`audit.spool.deliver`, one per failed attempt and one when the record is settled) are on the activity source `StepUpLoggingEncryptedSpoolExtensions.AuditDeliveryActivitySourceName` (`Lukdrasil.StepUpLogging.Audit.Delivery`). The library never registers it; pass it to `AddSource` to export the spans. Log correlation works without it.
- The stuck-record state is in memory only: after a restart, a record delivered on its first attempt in the new process logs nothing.

### The fsync cost

Every audit write through this sink costs one `fsync`: the record is flushed to the device, not
just the OS page cache, before `WriteAsync` returns, so a power loss right after cannot lose a
record the caller was already told was durable. That costs single-digit to tens of milliseconds on
ordinary SSDs, more on network storage, and it lands **on the business path** — the caller of
`AuditAsync`, not a background thread. Audit volume is usually small relative to overall traffic
(mutating operations, not every request), but account for it: nobody will guess that audit is the
source of the latency until they measure it.

Concurrent writers share fsyncs. A write that finds no fsync in flight is flushed at once on its
own; the writes that arrive while it runs are flushed together by the next one, into one group
file, and none of them returns before that fsync does. So the cost per write falls as writers
are added instead of rising, and a lone writer pays what it always has. On btrfs this matters
most: each fsync of a new file also writes about 80 KB of the filesystem's own metadata. Measured
on a LUKS-backed btrfs disk, 64 concurrent writers wrote 5 KB per record instead of 21 KB, at a
p99 of 2.9 ms instead of 19.4 ms (ADR 0020 D1). A spool holding group files cannot be read by
9.2.0 or earlier; drain it before downgrading.

## Generic host and command-line tools

`AddStepUpLogging` works on `Host.CreateApplicationBuilder()` without an HTTP pipeline, for a worker or a
command-line tool; `UseStepUpRequestLogging` is then not called.

- **Start one `Activity` per operation.** The pre-error buffer keys its events by `Activity.Current.TraceId`.
  Without an activity every event shares one `__global__` buffer, so an error flushes whatever any operation
  held back before it.

  ```csharp
  using (new Activity("import-orders").Start())
  {
      await importer.RunAsync();
  }
  ```

- **Set `OTEL_EXPORTER_OTLP_TIMEOUT` low.** Each OTLP export waits at most this many milliseconds (default
  `10000`). Disposing the host flushes two loggers, so a process whose collector does not answer exits after
  about twice the timeout: set `OTEL_EXPORTER_OTLP_TIMEOUT=1000` for a tool that should exit within seconds
  (ADR 0036).
- **Turn off the startup summary.** `SerilogStepUp__WriteStartupSummary=false` stops the one `Information` line
  per command, and the OTLP export it costs when the command logs nothing else. Unknown keys and options with no
  effect are still warned.
- **A size-limited text file** comes from a `Serilog:WriteTo` File sink rather than `logFilePath` (compact JSON,
  daily, 30 files, no size limit). `shared: true` lets several processes of the tool write the same file:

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

  Like every `Serilog:WriteTo` sink it sits behind the step-up level (ADR 0005), and it works in a native image
  without a `Using` entry.

## Native AOT

The library builds with `IsAotCompatible` and works in an application published with
`<PublishAot>true</PublishAot>` (ADR 0035):

- **The `Serilog` section needs no `Using` for the library's own sinks and enrichers.** In a native
  image there is no assembly scanning, so every `ReadFrom.Configuration` call is handed the Serilog
  assemblies the library references (Console, File, Async, OpenTelemetry, the Thread, Environment,
  Process and OpenTelemetry enrichers, Compact formatting). Under JIT nothing changes.
- **Formatter and console theme type strings of those packages (and `JsonFormatter` from Serilog core) work in a native image**:
  `CompactJsonFormatter`, `RenderedCompactJsonFormatter`, `Serilog.Formatting.Json.JsonFormatter`
  and the `ConsoleTheme`, `AnsiConsoleTheme` and `SystemConsoleTheme` members such as
  `Serilog.Sinks.SystemConsole.Themes.AnsiConsoleTheme::Code, Serilog.Sinks.Console`. A type string
  from any other package (for example a formatter from `Serilog.Expressions`) must be rooted by the
  application, for example with `<TrimmerRootAssembly Include="..." />`.
- **Any other config-only sink or enricher must be named in `Serilog:Using`** and its assembly rooted
  with `<TrimmerRootAssembly Include="..." />`, or configured in code through the `configure` hook.
  That includes a Serilog package the library pulls in only transitively, such as
  `Serilog.Sinks.Debug`, and the config names of `Serilog.Exceptions` and
  `Serilog.Enrichers.CallStack`, which the native reader leaves out on purpose; use the
  `EnrichWithExceptionDetails` and `EnrichWithCallStack` options instead.
- **The encrypted spool writes through source-generated JSON** with the same bytes as before. The
  values of `AuditEvent.Data`, `OldValues` and `NewValues` must be one of the declared types: `string`,
  `bool`, `byte`, `short`, `int`, `long`, `uint`, `ulong`, `float`, `double`, `decimal`, `Guid`, `DateTime`, `DateTimeOffset`,
  `DateOnly`, `TimeOnly`, `TimeSpan`, `JsonElement`, `Dictionary<string, object?>`, `object?[]`,
  `List<object?>`, `string[]` or `int[]`. An undeclared type throws `NotSupportedException` in a
  native image (under JIT it still serializes by reflection). Pass a DTO as a `JsonElement`:
  `JsonSerializer.SerializeToElement(dto, MyJsonContext.Default.MyDto)`.
- **`IAuditLogger<T>` needs a reference-type `T`.**

Features that rely on reflection-based dependencies, which report their own trim warnings and may
not work fully in a native image:

- Serilog.Settings.Configuration (the `Serilog` section itself).
- Serilog.Exceptions (`EnrichWithExceptionDetails`).
- Serilog.Enrichers.CallStack (`EnrichWithCallStack`).
- Serilog destructuring (`{@x}` in a message template).

## Performance

Benchmark results (k6 load test, 50 VUs, 3 minutes):

| Metric | Standard Serilog | StepUpLogging | Improvement |
|--------|------------------|---------------|-------------|
| Avg Latency | 1.19 ms | 0.98 ms | **-18%** ⚡ |
| P95 Latency | 2.12 ms | 1.64 ms | **-23%** ⚡ |
| Throughput | 165.77 req/s | 166.21 req/s | **+0.3%** |

See full [performance test results](tests/k6/performance_test_results.md).

Per-component BenchmarkDotNet benchmarks (log pipeline, sinks, enrichers, redaction, request logging, audit CPU and the encrypted spool), a recorded baseline and a ranked list of hot spots are in [docs/performance](docs/performance/README.md).

## How It Works

1. **Normal operation**: Logs at `BaseLevel` (e.g., Warning)
2. **Error detected**: `StepUpTriggerSink` automatically triggers step-up
3. **Step-up active**: Logs at `StepUpLevel` (e.g., Information) for configured duration
4. **Auto restore**: Returns to `BaseLevel` after duration expires

### Export Architecture

**Primary: OpenTelemetry OTLP** (Production-ready)
- Logs exported to OTLP collector (default: `localhost:4317`)
- Supports both gRPC and HTTP protocols
- Structured logging with full trace context correlation
- Resource attributes for service identification

**Fallback: Console Logging** (Development/Legacy)
- Enable via `EnableConsoleLogging: true` in configuration
- Useful for local development or direct log collection
- `ConsoleFormat` selects the format: `Json` (default, CompactJSON with every property) or `Text`, one
  readable line per event. Only the console changes: OTLP and the file sink stay structured.

```text
Timestamp=15:54:07.218 Level=WRN TraceId=c4fed5a2d96d1640c013ae014f5d162d SourceContext=PersonalTokens.DataAccess.KeycloakUserTokenIssuer Message="The PAT user token mint was refused with HTTP 400 and OAuth error invalid_scope: Invalid scopes: audience."
Timestamp=15:54:07.221 Level=ERR TraceId=c4fed5a2d96d1640c013ae014f5d162d SourceContext=Serilog.AspNetCore.RequestLoggingMiddleware Message="HTTP POST /api/pat/exchange responded 502 in 36.1778 ms" Jti=4ebece0627d94b5f9f37c969bb17d27f
```

`Text` writes one [logfmt](https://brandur.org/logfmt) line per event, every item as `Key=value`:
`Timestamp`, `Level`, the trace id as `TraceId=<trace id>`, `SourceContext` and the rendered `Message`,
then each `ConsoleTextProperties` entry the event has as `Name=value`, then `Exception` with the whole
exception and stack trace. Other properties that are not in the message template are not written to the
console. A value that is empty or holds a space, `=`, `"`, `\` or a control character is written in double
quotes with `"`, `\`, `\r`, `\n` and `\t` escaped and other control characters as `\u00XX`, so a logged
value cannot forge a key or a console line, and Loki `| logfmt` or Vector `parse_logfmt` read it as is.

`ConsoleTraceFormat: Traceparent` writes the trace token as the W3C
`traceparent=00-c4fed5a2d96d1640c013ae014f5d162d-c692a71cf2b6dbbb-01` instead, so a line can be pasted
into a trace lookup. The flags come from the event's `TraceFlags` and are `00` when it has none; an
event without a span id keeps `TraceId=`, and an event without a trace id has no trace token.

`ConsoleTextProperties` defaults to `["Jti", "Method", "Path", "StatusCode", "ElapsedMs"]`: the token id the request summary
carries, so the caller's identity stays on the console when OTLP is not available, and the summary's
fields as their own keys, so a line can be filtered by `StatusCode=` or `Path=` although the same values
are also in `Message`. Add your own identity properties; a configured list replaces the default, so keep
the entries you still want in it.

```json
{
  "SerilogStepUp": {
    "EnableConsoleLogging": true,
    "ConsoleFormat": "Text",
    "ConsoleTextProperties": [ "Jti", "UserId", "ClientId" ]
  }
}
```

**Optional: File Sink** (Archival/Compliance)
- Daily rolling files with 30-day retention
- Enable via `logFilePath` parameter in `AddStepUpLogging()`

**Config-Declared Sinks** — User-defined `Serilog:WriteTo` sinks in configuration now receive bypass-routed events (immediate logs, request summaries, pre-error buffer flushes) in addition to gated logs. Each entry is built once, and both loggers write to that one instance, so a config File sink needs no `shared: true` (ADR 0003).

## Configuration Options

Every option, with its type and effect, is also listed in [CONFIGURATION.md](CONFIGURATION.md).

| Option | Default | Environment Variable | Description |
|---|---|---|---|
| **Step-Up Behavior** |
| `Mode` | `Auto` | - | Step-up mode: `Auto`, `AlwaysOn`, `Disabled`, `Diagnostic` |
| `BaseLevel` | `"Warning"` | - | Normal log level |
| `StepUpLevel` | `"Information"` | - | Elevated log level during step-up |
| `DurationSeconds` | `3` | - | How long step-up remains active (Auto mode) |
| `MaxContinuousStepUpSeconds` | `0` (disabled) | - | Upper bound on a single continuous step-up window; forces a step-down and opens a cooldown when exceeded. `0` disables the cap. Must be `0` or `>= DurationSeconds`. |
| `StepUpCooldownSeconds` | `300` | - | Seconds triggers are ignored after the cap forces a step-down; ignored when the cap is disabled |
| `DiagnosticLevel` | `"Debug"` | - | Level the switch sits at while Diagnostic mode is active |
| `DiagnosticDurationMinutes` | `30` | - | How long Diagnostic mode lasts after startup, from 1 to 120 minutes |
| `NeverStepUpCategories` | `["Microsoft.EntityFrameworkCore.Database.Command"]` (applied only when not configured) | - | `SourceContext` prefixes the step-up never raises above `BaseLevel` (see below). A configured list replaces the default, `[]` pins nothing |
| `CategoryFloors` | `{}` | - | `SourceContext` prefix to minimum level; a matching category exports at `max(switch, floor)`. Floors are capped at `Warning` (see Category floors) |
| `FrameworkCategoryDefaults` | `Recommended` | `SerilogStepUp__FrameworkCategoryDefaults` | Built-in `Warning` floors for framework categories, applied when no `CategoryFloors` key matches; `None` turns them off (see Framework category defaults) |
| `DiagnosticExemptCategories` | `[]` | - | Floor prefixes that keep their floor during Diagnostic mode; each must be matched by a `CategoryFloors` key or, with `FrameworkCategoryDefaults` `Recommended`, a framework default prefix |
| `AlwaysExportCategories` | `[]` | - | `SourceContext` prefixes whose events are exported once, at any level, through the immediate path (see Always-export categories) |
| `NeverTriggerCategories` | `[]` | - | `SourceContext` prefixes whose `Error`/`Fatal` events never trigger step-up; they still export and flush their trace buffer (see Never-trigger categories) |
| **Pre-Error Buffering** |
| `EnablePreErrorBuffering` | `true` | - | Enable/disable pre-error buffering |
| `PreErrorBufferSize` | `100` | - | Max events per request before oldest are dropped |
| `PreErrorMaxContexts` | `1024` | - | Max concurrent request contexts; older ones are evicted |
| `PreErrorBufferExcludeCategories` | `[]` | - | `SourceContext` prefixes whose events below `Warning` are never buffered, so an error flush does not export them (see Pre-Error Buffering) |
| **OpenTelemetry Instrumentation** |
| `EnableActivityInstrumentation` | `true` | - | Enable/disable Activity creation (default-enabled, opt-out) |
| **OpenTelemetry** |
| `EnableOtlpExporter` | `true` when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, else `false` | - | Export logs to the OTLP endpoint; `true` without the variable exports to `http://localhost:4317` |
| (Endpoint/Protocol) | (env only) | `OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_EXPORTER_OTLP_PROTOCOL` | OTLP configuration (environment variables only) |
| **Additional Sinks** |
| `EnableConsoleLogging` | `false` | - | Enable console output (dev scenarios) |
| `ConsoleFormat` | `Json` | `SerilogStepUp__ConsoleFormat` | Console format: `Json` (CompactJSON) or `Text` (one logfmt line with `Timestamp`, `Level`, `TraceId`, `SourceContext`, `Message` and `Exception`); OTLP and file stay structured |
| `ConsoleTraceFormat` | `TraceId` | `SerilogStepUp__ConsoleTraceFormat` | Trace token of the `Text` console line: `TraceId` (`TraceId=<trace id>`) or `Traceparent` (W3C `traceparent=00-<trace id>-<span id>-<flags>`) |
| `ConsoleTextProperties` | `["Jti", "Method", "Path", "StatusCode", "ElapsedMs"]` | - | Properties written after the message in the `Text` console format as `Name=value` when the event has them; a configured list replaces the default |
| **Enrichers** |
| `EnrichWithExceptionDetails` | `true` | - | Enrich logs with structured exception details |
| `StructuredExceptionDetails` | `true` | - | Second switch for the same enricher; exception details are added only when both are `true` |
| `EnrichWithThreadId` | `false` | - | Include thread ID in log events |
| `EnrichWithProcessId` | `false` | - | Include process ID in log events |
| `EnrichWithMachineName` | `true` | - | Include machine name in log events |
| `EnrichWithCallStack` | `false` | - | Include call-stack information using Serilog.Enrichers.CallStack (https://github.com/hokagedami/serilog-stacktrace-enricher) |
| `EnrichWithEnvironment` | `true` | - | Include environment name (Development/Production) |
| `CaptureScopesOnException` | `true` | - | Add to an event that logs an exception the `BeginScope` and `LogContext` scopes open where it (or an inner exception) was thrown; a property the event already has keeps its value |
| **Request Logging** |
| `AlwaysLogRequestSummary` | `false` | - | Export one summary per request at `RequestSummaryLevel`, whatever the current level |
| `RequestSummaryLevel` | `"Information"` | - | Level of the inbound and outbound request summary |
| `RequestSummaryDetail` | `Full` | - | `Full`, `Compact` or `Minimal` (the `Compact` fields under short keys): which fields the inbound and outbound summary carries; the rendered message is the same. See [Request summary](#request-summary) |
| `RequestSummaryOnError` | `Keep` | - | `Keep` or `Omit`: with `Omit` a failed inbound request whose completion event is exported writes no summary, and the completion event carries its fields. See [Request summary](#request-summary) |
| `AlwaysLogOutboundRequestSummary` | `false` | - | Export one summary per `IHttpClientFactory` call, outermost in the handler chain; the audit and OTLP exporter clients are excluded. Read once at registration. See [Outbound request summary](#outbound-request-summary) |
| `CaptureRequestBody` | `false` | - | Capture POST/PUT/PATCH bodies during step-up |
| `MaxBodyCaptureBytes` | `16384` | - | Max bytes to capture from request body |
| `ExcludePaths` | `["/healthz", "/metrics", "/health"]` (applied only when not configured) | - | Paths to exclude from logging. A configured list replaces the defaults, `[]` excludes nothing |
| `AdditionalExcludePaths` | `[]` | `SerilogStepUp__AdditionalExcludePaths__0` | Paths appended to the effective `ExcludePaths`, same matching; the defaults stay unless `ExcludePaths` is configured |
| `RedactionRegexes` | `[]` | - | Regex patterns for redacting sensitive data. Always applied to request metadata and bodies; also applied to application log properties when `RedactLogEventProperties` is set — see [Security](#security) |
| `RedactionExemptProperties` | `["Jti", "Sid"]` | `SerilogStepUp__RedactionExemptProperties__0` | Property names (ordinal, case-sensitive) whose values are never redacted: the `RedactLogEventProperties` sweep skips them and `Jti` and `Sid` on the request summary keep their value when listed. A configured list replaces the default; `[""]` exempts nothing. Request inputs are always redacted. See [Security](#security) |
| `RedactLogEventProperties` | `false` | - | Opt-in: also sweep the string-valued and URI-like (`PathString`, `QueryString`, `HostString`, `Uri`) values of application log event properties with `RedactionRegexes`, nested ones in structures, sequences and dictionaries included, not just request metadata. See [Security](#security) |
| `AdditionalSensitiveHeaders` | `[]` | - | Custom sensitive header names, masked in request logging and in the header logs of `IHttpClientFactory` clients |
| `SensitiveQueryParameters` | built-in list (applied only when not configured) | `SerilogStepUp__SensitiveQueryParameters__0` | Query parameters whose values are masked as `[REDACTED]` in every query logged for an inbound request, with or without `RedactionRegexes`. A configured list replaces the built-in one, `[]` masks none. See [Sensitive query parameters](#sensitive-query-parameters) |
| `AdditionalSensitiveQueryParameters` | `[]` | `SerilogStepUp__AdditionalSensitiveQueryParameters__0` | Query parameters appended to the effective `SensitiveQueryParameters`; the built-in list stays unless `SensitiveQueryParameters` is configured |
| `VisibleOutboundHeaders` | built-in list (applied only when not configured) | `SerilogStepUp__VisibleOutboundHeaders__0` | Headers whose values the header logs of `IHttpClientFactory` clients show; every other value is `*`. A configured list replaces the built-in one, `[]` masks every value. Sensitive headers stay masked. Visible values skip `RedactionRegexes` unless `RedactLogEventProperties` is on, and export only at `Verbose`: a `"System.Net.Http.HttpClient": "Verbose"` `CategoryFloors` entry with `StepUpLevel` `Verbose`, or `Diagnostic` mode with `DiagnosticLevel` `Verbose`. See [Outbound header values](#outbound-header-values) |
| `AdditionalVisibleOutboundHeaders` | not set | `SerilogStepUp__AdditionalVisibleOutboundHeaders__0` | Headers appended to the effective `VisibleOutboundHeaders`; the built-in list stays unless `VisibleOutboundHeaders` is configured |
| `TrustForwardedHeaders` | `false` | - | When `true`, `ClientIp` is taken from the first `X-Forwarded-For` entry (v2 behavior). Only enable behind a proxy you control with `ForwardedHeadersMiddleware`. See [Security](#security). |
| `ClientIpLogging` | `Off` | `SerilogStepUp__ClientIpLogging` | `Off`, `Prefix` or `Full`: how `ClientIp`, `ForwardedFor` and the IP headers are logged. See [IP Address Detection](#ip-address-detection) |
| `ClientIpLoggingOnClientError` | `Full` | `SerilogStepUp__ClientIpLoggingOnClientError` | `Off`, `Prefix` or `Full`: the mode for a 4xx request when higher than `ClientIpLogging` |
| `ClientIpAudit` | `Off` | `SerilogStepUp__ClientIpAudit` | `Off`, `Prefix` or `Full`: how audit `SourceIp` is written |
| `TreatServerErrorStatusAsError` | `true` | - | When `false`, a request completing with status >= 500 but **no** exception is logged at Warning instead of Error, so it does not trigger step-up. Set this in a reverse proxy / BFF where most 5xx are relayed from a backend. An unhandled exception is still Error. |
| **Hosting** |
| `SetStaticLogger` | `false` | - | When `true`, the built logger is assigned to Serilog's static `Log.Logger` and host dispose calls `Log.CloseAndFlush()` (pre-5.0.0 behavior). By default `Log.Logger` is left unchanged: log through DI `ILogger<T>`. Read once at registration. See [MIGRATION.md](MIGRATION.md#migrating-to-v500). |
| `WriteStartupSummary` | `true` | `SerilogStepUp__WriteStartupSummary` | When `false`, the startup report leaves out its `Information` line with the effective configuration; its Warnings are still written. See [Generic host and command-line tools](#generic-host-and-command-line-tools) |
| **Service Identification** |
| `ServiceVersion` | `null` | - | `ServiceVersion` property on every event; not added when unset |
| `ServiceInstanceId` | `null` | - | `ServiceInstanceId` property on every event; not added when unset |

### Categories the step-up never raises (`NeverStepUpCategories`)

When an error trips the step-up, every category without a floor is exported at `StepUpLevel` for the whole
window. That is usually what you want, but a few high-volume categories turn the window into a
flood. EF Core is the canonical case: it logs every executed SQL command under
`Microsoft.EntityFrameworkCore.Database.Command` at `Information`, so the first error in a
DB-backed service would export the application's entire SQL traffic for `DurationSeconds` — a
volume and cost spike that lands exactly during an incident, and one that carries the raw SQL
(with `EnableSensitiveDataLogging`, the parameter values too).

`NeverStepUpCategories` is a list of Serilog `SourceContext` prefixes that are pinned to
`BaseLevel` even while the switch is raised. A listed category is not silenced — its `Warning`
and `Error` events still export — only the step-up's extra verbosity is withheld from it.
Matching is ordinal: a `SourceContext` matches a prefix when it is equal to it, or when it
continues with a `.` (so `…Database.Command` also covers `…Database.Command.Internal`, but not
`…Database.CommandBuilder`). The default holds exactly one entry, the EF command category.

The list has no effect in `StepUpMode.AlwaysOn`: that mode never steps up, so there is nothing
to suppress, and a developer running it locally wants to see the SQL.

`StepUpMode.Diagnostic` also lifts the pin for its whole window. With the default list, EF
`Database.Command` SQL (and its parameters when `EnableSensitiveDataLogging` is on) is exported
for up to 120 minutes. To keep it quiet during the window, add a `CategoryFloors` entry for the
category and a `DiagnosticExemptCategories` entry for it (see [Diagnostic mode](#diagnostic-mode)).

One caveat: the deny-list gates the export path only. The pre-error buffer is deliberately **not**
filtered by it. With `FrameworkCategoryDefaults` `Recommended` (the default) the EF command category is
kept out of the buffer anyway (see [Framework category defaults](#framework-category-defaults)). With
`None`, when the buffer flushes on an error it still carries the SQL that led up to that error, and
unless you set `RedactLogEventProperties` it carries it **unredacted**: the SQL command text is a
property of an ordinary log event, not request metadata, so only that flag brings it in scope (see
[Security](#security)). Treat EF as a channel that can leak secrets: do not log sensitive values
through it.

A configured list replaces the default entry. To restore the pre-3.1.0 behaviour (step-up raises
every category, including EF SQL), set it empty and turn the framework defaults off, because they keep
EF SQL at `Warning` too:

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

`CategoryFloors` maps a `SourceContext` prefix to a minimum level. A matching category exports at
`max(switch, floor)`, so a floor only ever hides events, never adds them: a floor below the current
switch level changes nothing. Use it to keep a noisy category quiet while the rest of the app is
stepped up.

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

- A prefix matches a category equal to it, or one that begins with it followed by a `.`, ordinal and
  case-sensitive, the same rule as `NeverStepUpCategories`.
- When several keys match, the most specific (longest) one decides, so a sub-category can sit below
  its parent's floor.
- Floors apply in every `Mode`, `AlwaysOn` and `Disabled` included. When both a floor and a
  `NeverStepUpCategories` entry apply, the higher minimum wins.
- A floor above `Warning` fails startup, so a floor never hides an `Error`.
- An event a floor rejects is a held-back event: with `EnablePreErrorBuffering` on, an `Error` in the
  same trace exports it exactly once if it is at or above `StepUpLevel`. Below `StepUpLevel` it is
  dropped, for example an exempt floored `Debug` event during Diagnostic mode.
- During Diagnostic mode every floor is lifted except for categories under a
  `DiagnosticExemptCategories` prefix, which keep the floor of their most specific matching key.
  An exempt prefix that no `CategoryFloors` key matches fails startup.

### Framework category defaults

`FrameworkCategoryDefaults` (default `Recommended`) applies built-in floors to framework categories whose
`Information` events repeat the request summary or a span. Their events below `Warning` are neither
exported during a step-up window nor flushed by an `Error`, so a failing request exports the
application's events and the request summary instead of the framework's progress lines.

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

- `Warning`, `Error` and `Fatal` events of these categories are exported as before.
- Health checks get no floor, but their `Error` and `Fatal` events never trigger a step-up, as if the prefix
  were in `NeverTriggerCategories`. .NET logs every `Unhealthy` result at `Error` on every probe, so one failing
  check would otherwise keep the service stepped up. The result is still exported and still flushes its trace. A
  `CategoryFloors` entry for the prefix sets a floor but does not make the checks trigger; only
  `FrameworkCategoryDefaults` `None` does.
- CORS and the YARP forwarder are still flushed on an error, because a failed CORS check or a
  forwarding error explains the failure.
- Authentication, Authorization, Antiforgery, Kestrel, DataProtection and
  `Microsoft.Hosting.Lifetime` are not listed.
- A `CategoryFloors` entry overrides the defaults for every category it matches, even when a default
  prefix is longer, and is flushed on an error like any floor. Add it to
  `PreErrorBufferExcludeCategories` to keep it out of the flush. A broad key such as
  `"Microsoft": "Warning"` therefore brings the flush back for every `Microsoft.*` default.
- `AlwaysOn` does not apply the defaults. Diagnostic mode lifts them unless a
  `DiagnosticExemptCategories` entry keeps them; such an entry may name a default prefix.

Each default that is not flushed on error also gets a **root cutoff** (ADR 0049): below `Warning`
the root logger drops the category's events before they are built, since nothing could export,
hold or trigger on them. `ILogger.IsEnabled` below `Warning` is therefore `false` for those
categories, and a factory `HttpClient` call costs 0.7 us and 2.6 KB instead of 8.0 us and 25 KB.
The cutoff is never stricter than the category options:

- A `CategoryFloors` or `AlwaysExportCategories` key equal to or above the prefix removes the
  cutoff, so `"System.Net.Http.HttpClient": "Verbose"` makes `IsEnabled` true again. A key below
  the prefix, such as `System.Net.Http.HttpClient.Keycloak`, keeps only that key's sources uncut.
- `None`, `AlwaysOn` and the `configure` hook of `AddStepUpLogging` cut nothing, and Diagnostic
  mode cuts nothing until it ends.
- `Warning`, `Error` and `Fatal` are never cut.
- A `Serilog:MinimumLevel:Override` entry for the prefix or a parent of it removes the cutoff,
  so the entry governs. An entry below the prefix governs only its own sources.
- The startup summary names the cutoffs in effect (`root cutoffs ...`, or `none`).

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

The setting replaces seeded defaults on purpose: the configuration binder cannot remove a key from a
dictionary or an entry from an array, so a default stored in `CategoryFloors` could not be cleared
from appsettings. See docs/adr/0029-framework-category-defaults.md.

### Always-export categories

`AlwaysExportCategories` lists `SourceContext` prefixes whose events are exported once, at any
level, whatever the current step-up state. A matching event is marked `IsImmediate=true` and takes
the same path as `LogImmediate`: the step-up gate skips it and the pre-error buffer never holds it,
so a later error in the same trace does not export it a second time. Matching uses the same prefix
rule as `NeverStepUpCategories`. With `RedactLogEventProperties` on, these events are redacted like
any other. Blank entries are ignored. Default: empty. A root `Serilog:MinimumLevel:Override` set above the
event's level still drops the event before the enricher sees it, so the list cannot bring such an
event back. A `Logging:LogLevel` filter has no effect on it.

```json
{
  "SerilogStepUp": {
    "BaseLevel": "Warning",
    "AlwaysExportCategories": [ "Microsoft.Hosting.Lifetime" ]
  }
}
```

With this configuration the host's "Application started" Information is exported although
`BaseLevel` is Warning.

### Never-trigger categories

`NeverTriggerCategories` (default `[]`) lists `SourceContext` prefixes whose `Error` and `Fatal`
events never trigger step-up. Use it for a category that logs errors it recovers from itself,
such as a retry library, so every transient failure does not raise the level for the whole
service.

Only the trigger is skipped. The error itself is exported, and it still flushes the held-back
events of its trace from the pre-error buffer. Matching follows the same prefix rule as
`NeverStepUpCategories`: the category equals the prefix, or starts with it followed by a `.`.
Blank entries are ignored. With `FrameworkCategoryDefaults` `Recommended`, health check results
(`Microsoft.Extensions.Diagnostics.HealthChecks`) never trigger either, without being listed here.

```json
{
  "SerilogStepUp": {
    "NeverTriggerCategories": ["Polly"]
  }
}
```

### Diagnostic mode

`Mode: "Diagnostic"` raises verbosity for a fixed window after startup, for example to watch a new
deployment. It is entered only at startup; there is no runtime API.

```json
{
  "SerilogStepUp": {
    "Mode": "Diagnostic",
    "DiagnosticLevel": "Debug",
    "DiagnosticDurationMinutes": 30
  }
}
```

- The switch starts at `DiagnosticLevel` and stays there for `DiagnosticDurationMinutes` (1 to 120).
  When the window ends, the controller runs as `Auto` at `BaseLevel`.
- While Diagnostic is active, `Trigger()` does nothing and `IsSteppedUp` is `true`. Nothing carries
  over: an error during the window does not start a step-up after it ends.
- Every floor is lifted during the window except for `DiagnosticExemptCategories` prefixes (see
  [Category floors](#category-floors)).
- The `NeverStepUpCategories` pin is lifted during the window. With the default list, EF
  `Database.Command` SQL (and its parameters when `EnableSensitiveDataLogging` is on) is exported
  for the whole window, up to 120 minutes. To keep it quiet, add a `CategoryFloors` entry for
  `Microsoft.EntityFrameworkCore.Database.Command` (for example `"Warning"`) and list the same
  prefix in `DiagnosticExemptCategories`.
- The window is timed by the `TimeProvider` registered in DI, or `TimeProvider.System` when none is.
- A start Warning is written at startup and an end Warning when the window ends, both through the
  bypass logger: `StepUp Diagnostic mode active at {DiagnosticLevel} for {DurationMinutes} min until {ExpiresAt}`
  and `StepUp Diagnostic mode ended, running as Auto at {BaseLevel}`. Disposing the host before the
  window ends writes no end Warning.
- A startup Warning is written when `DiagnosticLevel` is not more verbose than `BaseLevel`, since the
  mode then cannot increase verbosity.
- `stepup_diagnostic_active` reads 1 during the window and 0 after it; `stepup_active` stays 0.
- With `CaptureRequestBody=true`, request bodies are captured (still redacted) for the whole window,
  because body capture follows `IsSteppedUp`.

## Security

Three security properties are worth understanding before you deploy:

### Client IP is only as trustworthy as your proxy configuration

`X-Forwarded-For` is client-supplied and trivially spoofable. Setting `TrustForwardedHeaders:
true` blindly trusts its first entry as `ClientIp`, letting any caller forge the logged IP —
only enable it behind a proxy you fully control. By default the library does not trust XFF:
`ClientIp` comes from `HttpContext.Connection.RemoteIpAddress`. If you run behind a reverse
proxy and need the real client address, configure ASP.NET Core's
[`ForwardedHeadersMiddleware`](https://learn.microsoft.com/aspnet/core/host-and-deploy/proxy-load-balancer)
with your known proxies so `Connection.RemoteIpAddress` reflects the true client, and leave
`TrustForwardedHeaders` at `false`. Unless `ClientIpLogging` is `Off`, the header is logged (redacted, and masked per entry under `Prefix`) as
`ForwardedFor` for diagnostics.

### Redaction: always-on for request data, opt-in for application logs

`RedactionRegexes` is always applied to the request path (summary `Path`, the "HTTP ..." event's
`RequestPath` and the `LogRequest` span's `http.target`), query strings, route values, headers,
and request bodies. It also always covers the path-bearing properties of every exported event,
the request summary and the pre-error buffer flush included: the `RequestPath` that ASP.NET Core's
hosting log scope attaches to every event logged during a request, and the `Path` of
`Microsoft.AspNetCore.Hosting.Diagnostics` events. `ExcludePaths` still matches the raw path. On its own it does **not** scan the rendered text of arbitrary log messages — a secret
passed as a message-template argument (`logger.LogInformation("token={T}", secret)`) is left
alone.

Set `RedactLogEventProperties: true` to also sweep the string-valued properties of
application log events with the same `RedactionRegexes`, so the example above **is** redacted
once the flag is on. Values nested in a destructured object (`{@user}`), a sequence, a dictionary
or the structured `ExceptionDetail` are swept too; a value with no match keeps its type and
structure, and dictionary keys are never redacted. URI-like values (`PathString`, `QueryString`, `HostString`, `Uri`) are swept
too: each is matched on its `ToString()` form, for `Uri` the decoded form the exporter renders,
and exported as the redacted string when a pattern matched. Other non-string scalars (numbers,
GUIDs, dates) are left as they are. The exception's message, stack trace and full text are redacted
too; a redacted exception is exported as a replacement whose OTLP `exception.type` is
`Lukdrasil.StepUpLogging.RedactedException`, with the original type name at the start of its text.
It does not touch message-template text: an interpolated `logger.LogInformation($"token={t}")`
bakes the value into the template and produces no property, so it is logged verbatim whatever the
flag says. It skips the twelve top-level properties the library stamps itself (`TraceId`, `SourceContext`,
`ServiceInstanceId` and nine more — the `RedactLogEventProperties` XML doc lists them and the
reason for each). And it never sees the four events the library writes straight to the bypass
logger — the request summary, the startup level-ordering warning, and the step-up and step-down
warnings — which do not pass root
enrichment. Do not log secrets in interpolated message templates.

`RedactionExemptProperties` lists property names whose values the patterns never touch, for an
identifier that a broad pattern would otherwise mask: with a UUID pattern, Keycloak's
`jti` (`onrtac:<uuid>`) would come out as `onrtac:[REDACTED]`. The default list, `["Jti", "Sid"]`,
keeps the token id and the session id on the request summary, the request completion event and,
with `RedactLogEventProperties` on, in the sweep; a configured list replaces the default, and
`[""]` exempts nothing; the same UUID in the request path or in any other property is still redacted. Names match
ordinal and case-sensitive, by name only: a secret you log under a listed name is exported in
clear. The request path, query string, headers, route values and body are always redacted,
whatever the list holds.

```json
{
  "SerilogStepUp": {
    "RedactionRegexes": [ "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}" ],
    "RedactionExemptProperties": [ "Jti", "Sid" ]
  }
}
```

The flag has a running cost worth sizing before you enable it. The sweep sits on the root pipeline,
behind the same enrichment gate as the library's other root enrichers, so it runs on an event some sink
can use: one at or above `min(live level switch, StepUpLevel, Error)`, or marked `IsImmediate` or
`IsRequestSummary`. A `Debug` event the level switch drops and nothing else reads is not swept. (Events
filtered out by a `Serilog:MinimumLevel:Override` are dropped before enrichment and are never swept
either.) The gate is off when you set the `configure` hook, because a sink it adds
on the Verbose root receives every event; the sweep then runs on every event that reaches the root.
Per swept event the work is one regex replace per configured pattern per non-excluded string-valued
value, nested ones included, each scaling with the length of the value; when every pattern is linear-time and they
share their options, one scan for the whole list replaces those replaces on a value that matches none of
them. No figure is published here: a measurement taken against this README's sample patterns would not
transfer to yours. The lever is the pattern list — keep `RedactionRegexes` short and each pattern
narrow rather than open-ended. With the flag off, or with no patterns configured, the enricher is not
registered at all and there is no per-event cost.

One consequence of the gate: a root `Serilog:Filter` sees the properties of a skipped event unredacted.
A filter only decides and exports nothing, so this matters only if your filter logs or forwards the
properties of the events it inspects. The library's own sinks refuse a skipped event; the one exception is the narrow race of ADR 0026 D3, where
a log call made by a root filter or a `SelfLog` handler between the gate and `StepUpSink` can let one
event through unenriched and unredacted, and then only if the switch was also lowered by hand in that window.

### Sustained-error cost amplification

Step-up raises verbosity on errors, which raises telemetry cost. `MaxContinuousStepUpSeconds`
bounds a *single continuous* step-up window and then opens a cooldown, but an attacker pacing
triggers to fire just outside the cooldown still obtains sustained verbosity at a reduced duty
cycle. This is by design (see ADR 0010): the library cannot distinguish malicious from
legitimate error bursts. Collector-side sampling / quota / rate limiting remains the backstop
for uncapped cost, especially when the cap is disabled (`MaxContinuousStepUpSeconds = 0`, the
default).

## OpenTelemetry Activities & Metrics

### Activities

When `EnableActivityInstrumentation` is enabled (default), these activities are created:
- **Request-level**: `LogRequest` (server-side span) tracking entire HTTP request
- **Operation-level**: `TriggerStepUp`, `PerformStepDown`, `FlushBufferedEvents` (internal operations)
- **Sub-operation**: `ApplyRedaction`, `CaptureRequestBody` (child spans of LogRequest)

Activities include W3C trace context tags and semantic conventions:
- `http.scheme` - Protocol (http/https)
- `http.host` - Host header value
- `security.redaction_applied` - Whether redaction was performed

### Metrics

Exposed metrics for monitoring:

- `stepup_trigger_total` - Total number of step-up triggers
- `stepup_active` - Whether step-up is currently active (0 or 1)
- `stepup_diagnostic_active` - Whether Diagnostic mode is currently active (0 or 1); `stepup_active` stays 0 during Diagnostic
- `stepup_duration_seconds` - Duration histogram of step-up windows
- `request_body_captured_total` - Number of requests with captured body
- `request_redaction_applied_total` - Number of requests with redaction applied
- `buffer_events_total` - Total events buffered by pre-error buffer
- `buffer_flushed_events_total` - Events flushed due to error
- `buffer_flush_total` - Number of buffer flush operations
- `buffer_evicted_contexts_total` - Contexts evicted due to LRU pressure

## License

MIT © Lukdrasil
