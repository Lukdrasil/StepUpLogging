# Request logging

Part of the [Lukdrasil.StepUpLogging](../README.md) documentation.

## Request Logging

`UseStepUpRequestLogging()` has its own request logging options. `Configure<RequestLoggingOptions>` does not affect it.

Do not add Serilog's `UseSerilogRequestLogging()`. It writes a second, unredacted completion event per request. On the first such foreign event the library logs one Warning naming `UseSerilogRequestLogging` (remove it). The event itself is exported or dropped as before. The library sees it only if it goes through the StepUp logger. With `SetStaticLogger` false (default) and no `RequestLoggingOptions.Logger`, Serilog.AspNetCore writes to the static `Log.Logger`, so no Warning.

The middleware adds to each request:

### Captured Information

- **RequestPath**: trailing slashes removed
- **QueryString**
- **RouteParameters**: e.g. `{id}`, `{role}`. A value inside a redacted part of the path becomes `[REDACTED]`
- **Headers**: sensitive ones redacted
- **ClientIp**: `Connection.RemoteIpAddress`, or the first `X-Forwarded-For` entry with `TrustForwardedHeaders` (see [Security](../README.md#security)), as `ClientIpLogging` says. Omitted when unknown or `Off`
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
| `ClientIp` | yes | yes | `Connection.RemoteIpAddress`, or first `X-Forwarded-For` entry with `TrustForwardedHeaders` ([Security](../README.md#security)), per `ClientIpLogging` (on 4xx, `ClientIpLoggingOnClientError` if higher). Omitted under `Off` |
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

Only the logs change. Request headers reach your app and downstream services unchanged. All options: [CONFIGURATION.md](../CONFIGURATION.md).

`ClientIp` source:

1. **Default (`TrustForwardedHeaders: false`)**: `HttpContext.Connection.RemoteIpAddress`. `X-Forwarded-For` (XFF) is client-supplied and spoofable, so it is **not** trusted. Unless `ClientIpLogging` is `Off`, XFF is logged as `ForwardedFor` (redacted) for diagnostics.
2. **`TrustForwardedHeaders: true`**: first `X-Forwarded-For` entry if present (v2 behavior). Only behind a reverse proxy you control **and** with `ForwardedHeadersMiddleware` configured. See [Security](../README.md#security).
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
- These `Trace` events of `System.Net.Http.HttpClient` are floored at `Warning` by the [framework defaults](category-control.md#framework-category-defaults). They export only when a `CategoryFloors` entry or Diagnostic mode lowers the floor and the level is `Verbose`, e.g. a `"System.Net.Http.HttpClient": "Verbose"` floor with `StepUpLevel` `Verbose`, or `Diagnostic` mode with `DiagnosticLevel` `Verbose`.
