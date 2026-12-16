# Context

Domain terms of `Lukdrasil.StepUpLogging`.

- **floor**: a per-prefix minimum level from `CategoryFloors`. It only raises the category's
  minimum to `max(switch, floor)` and never makes the category more verbose. Avoid: override,
  category level.
- **framework default**: (ADR 0029) a built-in floor rule for a framework category, applied by
  `FrameworkCategoryDefaults` only when no `CategoryFloors` key matches; it may also keep the category
  out of the pre-error buffer. Avoid: default floor, system level.
- **root cutoff**: (ADR 0049) the level below which the root logger discards a framework default
  category's events before it builds them, so nothing downstream sees them. It never drops an event the
  category rules would export, hold or let trigger. Avoid: override, raised root.
- **Diagnostic mode**: `Mode = Diagnostic`, entered only at startup. The switch sits at
  `DiagnosticLevel` for `DiagnosticDurationMinutes`, then the controller returns to a normal mode.
  Avoid: debug mode, verbose mode.
- **exempt category**: a prefix in `DiagnosticExemptCategories` that keeps its floor during
  Diagnostic. Avoid: pinned category.
- **held-back event**: (ADR 0023) an event `StepUpSink` did not export, handed to
  `PreErrorBufferSink.Hold`. Avoid: gated event.
- **scope RequestPath**: (#66) the `RequestPath` property ASP.NET Core's hosting log scope adds,
  which Serilog.Extensions.Logging pushes onto `LogContext` so every logger with `FromLogContext`
  attaches it. Avoid: hosting path, MEL path.
- **path-bearing property**: (#66) an event property that repeats the request path: `RequestPath`
  on any event, `Path` on `Microsoft.AspNetCore.Hosting.Diagnostics` events. Avoid: path field,
  URL property.
- **native image**: (ADR 0035) a consumer app published with `PublishAot=true`, where
  `RuntimeFeature.IsDynamicCodeSupported` is false and reflection-based JSON is off. Avoid: AOT build, trimmed app.
- **stuck record**: (ADR 0037) a spooled audit record with at least one failed delivery attempt in this
  process, still in the spool. Avoid: failed record, pending record.
- **record trace**: (ADR 0037) the trace a stuck record's retry warnings and its closing entry share.
  Avoid: delivery trace, spool trace.
- **client prefix**: (ADR 0042) the network, /24 for IPv4 and /48 for IPv6, written in CIDR form in place of the
  client address when `ClientIpLogging` or `ClientIpAudit` is `Prefix`. Avoid: anonymized IP, truncated IP,
  masked IP.
- **client error request**: an inbound request answered with a status from 400 to 499. Its caller's identity is
  logged as `ClientIpLoggingOnClientError` says, never less than `ClientIpLogging`. A 4xx is a suspicion, not proof
  of an attack. Avoid: attack, suspicious request, failed request (ADR 0043: >= 400 or an exception).
- **sensitive header**: (ADR 0048) a header whose value never appears in any log, inbound or outbound, whatever any
  other setting says. Avoid: secret header, protected header.
- **visible outbound header**: (ADR 0048) a header of an outgoing `IHttpClientFactory` call whose value its header log
  shows, because it is listed as visible and is not a sensitive header. Avoid: allowed header, safe header, logged header.
- **masked header value**: (ADR 0048) a header value replaced in the log by a fixed marker (`*` outbound, `[REDACTED]`
  inbound), so the name stays and the value is gone. Avoid: hidden value, starred value; "redacted" is kept for values
  rewritten by `RedactionRegexes`.
- **sensitive query parameter**: a query string parameter whose value never appears in any query the library writes
  for an inbound request, whatever any other setting says. A query the app logs itself is not covered. Its name stays and its value is masked. Avoid: secret parameter, query secret.
- **foreign completion event**: a request completion event written by a request logging middleware other than StepUp's,
  typically a `UseSerilogRequestLogging` left in the app. Avoid: duplicate request log, legacy event.
