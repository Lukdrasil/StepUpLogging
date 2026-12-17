Upgrading with an agent? [docs/agents/upgrade-consumer.md](docs/agents/upgrade-consumer.md) is a prompt that applies
these sections in order and then proves that only the library writes logs.

Every example below uses the options section name `StepUp`. Before 10.4.0 the section was `SerilogStepUp`, so on an
older version write the examples under that name.

# Migrating to v10.4.0

## The options section is `StepUp`

**What changed.** `AddStepUpLogging()` reads its options from the `StepUp` section. `SerilogStepUp` is deprecated but
still read: when no key is set under `StepUp`, the library binds `SerilogStepUp` as before and the startup report writes
one Warning:

```
The configuration section SerilogStepUp is deprecated: rename it to StepUp, and the environment variables SerilogStepUp__* to StepUp__*.
```

The choice is per section, not per key. Once any key is set under `StepUp`, from any source, `SerilogStepUp` is not
read at all and a Warning says it is ignored. Rename every source of the section together (JSON files, environment
variables, Helm values, Compose files, Kubernetes manifests, launch profiles), or a setting left under the old name is
lost. A `configSectionName` you pass to `AddStepUpLogging` is read as given, with no fallback, so
`configSectionName: "SerilogStepUp"` keeps the old name without a Warning.

**Why.** Environment variables named `SerilogStepUp__*` were easy to confuse with Serilog's own `Serilog__*` section.

**Migrate.** Rename the section key in every `appsettings*.json`:

```json
{ "SerilogStepUp": { "BaseLevel": "Warning" } }
```

becomes

```json
{ "StepUp": { "BaseLevel": "Warning" } }
```

and every environment variable `SerilogStepUp__X` to `StepUp__X`, for example `SerilogStepUp__ExcludePaths__0` to
`StepUp__ExcludePaths__0`. Nothing else changes.

# Migrating to v10.3.0

## `ILogger.IsEnabled` is false below `Warning` for cut framework categories

**What changed.** The library adds a root cutoff for each framework default that is not kept in the pre-error buffer:
`Microsoft.AspNetCore.Hosting.Diagnostics`, `Microsoft.AspNetCore.Routing`, `Microsoft.AspNetCore.Mvc`,
`Microsoft.AspNetCore.Http.HttpResults`, `Microsoft.AspNetCore.Http.Result`, `Microsoft.AspNetCore.StaticFiles`,
`System.Net.Http.HttpClient`, `Polly`, `Microsoft.EntityFrameworkCore.Database.Command`,
`Microsoft.EntityFrameworkCore.Infrastructure` and `Npgsql.Command`. Below `Warning` the root logger drops their events
before they are built, so `ILogger.IsEnabled(LogLevel.Information)` and lower is `false` for those categories. Until
10.2.0 it was `true` at every level. Diagnostic mode cuts nothing until it ends. What is exported, held in the
pre-error buffer or starts a step-up does not change: those events were always dropped. A root `Serilog:Filter` no
longer sees them. The startup report names the cutoffs in effect (`root cutoffs ...`). See CONFIGURATION.md,
"Categories", and ADR 0049.

**Why.** Building events that are always dropped made one factory `HttpClient` call cost 8.0 us and 25 KB instead of
0.7 us and 2.6 KB, and every ASP.NET Core hosting event 460 ns instead of 26 ns.

**Migrate.** Nothing, unless your code reads `IsEnabled` for one of these categories and needs `true`. To restore it
for one prefix, set a `Verbose` floor for it, which removes that cutoff and changes no export:

```json
{ "StepUp": { "CategoryFloors": { "System.Net.Http.HttpClient": "Verbose" } } }
```

That floor replaces the framework default for the prefix, so its events below `Warning` are exported during a step-up
and flushed by an error again. To restore every prefix, and the 10.2.0 output with it:

```json
{ "StepUp": { "FrameworkCategoryDefaults": "None" } }
```

If you set `Serilog:MinimumLevel:Override` for `System.Net.Http.HttpClient` at `Warning` to get this effect before
10.3.0, remove it: the cutoff does the same, and unlike the override it is lifted in Diagnostic mode.

## A replaced StepUp pipeline fails at startup

**What changed.** `UseStepUpRequestLogging()` throws an `InvalidOperationException` when the StepUp logging pipeline was
not built. That happens when `builder.Host.UseSerilog(...)` or `builder.Services.AddSerilog(...)` runs after
`AddStepUpLogging()`: the last Serilog registration wins, so no StepUp output, step-up or startup report ran, and until
10.3.0 nothing said so.

Hosts without HTTP now fail on a replaced pipeline too. `AddStepUpLogging()` registers a hosted service that throws the
same exception when the host starts, so a worker or command-line host built with `Host.CreateApplicationBuilder()`
fails at `StartAsync` (or `Run`). The host starts hosted services in registration order, so a hosted service
registered before `AddStepUpLogging()` starts first and runs on the replaced pipeline until the check throws. In a web
app `UseStepUpRequestLogging()` still throws first. A host that is built but
never started, such as a tool that only resolves services from `host.Services`, runs no hosted service and is not
checked: make sure `AddStepUpLogging()` is the last Serilog registration there yourself.

**Migrate.** If the host now fails with this message, remove the other `UseSerilog` or `AddSerilog` call, or move
`AddStepUpLogging()` after it. Sinks, enrichers and levels it set belong in the `Serilog` configuration section or the
`configure` callback of `AddStepUpLogging`.

## Remove `UseSerilogRequestLogging`

**What changed.** An app's own `app.UseSerilogRequestLogging(...)` or `services.Configure<RequestLoggingOptions>(...)`
no longer changes the completion event of `UseStepUpRequestLogging()`. Before 10.3.0, Serilog.AspNetCore handed one
shared options instance to both middlewares, so the last configuration won for both: the completion event could carry
the app's unredacted `Authorization`, query string, headers or body and lose the library's redacted fields and level.

**Migrate.** Remove `UseSerilogRequestLogging` and any `Configure<RequestLoggingOptions>`. A kept
`UseSerilogRequestLogging` still writes a second completion event per request, with its own fields and no redaction.
Move what its `EnrichDiagnosticContext` added to `IDiagnosticContext.Set` calls in your endpoints or middleware, which
the library's completion event carries.

The library writes one Warning naming `UseSerilogRequestLogging` the first time such a foreign completion event reaches
its pipeline. It cannot see one written to a static `Log.Logger` it does not own (`SetStaticLogger` false, the
default), so search the code for `UseSerilogRequestLogging` too.

## Remove a bootstrap logger that writes to stdout

A `Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger()` kept from a plain Serilog setup
writes plain text lines, such as "Starting web host", before the host is built. With `EnableConsoleLogging` and
`ConsoleFormat` `Json` they land in the JSON stdout and break a collector that parses every line. Remove the bootstrap
logger, or write it somewhere other than stdout, such as stderr or a file.

## `RedactLogEventProperties` redacts nested values

**What changed.** With `RedactLogEventProperties` on, `RedactionRegexes` also apply to the strings nested in a
destructured object (`{@user}`), a sequence, a dictionary value and the structured `ExceptionDetail`. Until 10.2.0 only
top-level string properties were redacted. A value with no match keeps its type and structure, and dictionary keys
are never redacted. With the flag off nothing changes. See ADR 0022.

**Migrate.** Nothing, unless a pattern is broad enough to match values you want to keep: check the exported fields of
destructured objects and exception details for unexpected `[REDACTED]`, and narrow the pattern. A field nested under a
`RedactionExemptProperties` name is redacted, because that list names top-level properties only.

## `RedactLogEventProperties` redacts exception text

**What changed.** With `RedactLogEventProperties` on, `RedactionRegexes` also apply to the message, stack trace and
full text of a logged exception, in every output: `@x` in console and file, and the OTLP `exception.message` and
`exception.stacktrace`. Until 10.2.0 the exception text was exported unredacted. An event whose exception holds a match
is exported with a replacement exception, so its OTLP `exception.type` is `Lukdrasil.StepUpLogging.RedactedException`;
the original type name stays at the start of the exception text. An exception with no match is exported unchanged.
With the flag off nothing changes. See ADR 0022.

**Migrate.** If a dashboard or alert groups by `exception.type`, expect `Lukdrasil.StepUpLogging.RedactedException`
on events where something was redacted, and find the original type at the start of `exception.stacktrace`. Check
that no pattern is broad enough to match ordinary exception text, such as type names or file paths.

## Sensitive query parameters are masked, `code` included

**What changed.** The values of sensitive query parameters are masked as `[REDACTED]`, name kept, in every query the
library writes for an inbound request: the completion event `QueryString`, the request summary and the `QueryString`
of `Microsoft.AspNetCore.Hosting.Diagnostics` events. This happens with no
`RedactionRegexes` configured. Before 10.3.0, `?password=hunter2&token=abc` was exported unchanged. The built-in list is
`password`, `passwd`, `pwd`, `secret`, `client_secret`, `token`, `access_token`, `refresh_token`, `id_token`, `api_key`, `apikey`, `code`, `sig`, `signature`, `X-Amz-Signature`, `X-Amz-Credential`, `X-Amz-Security-Token`. Names match decoded, ignoring case. `RedactionRegexes` still apply after the masking. The `LogRequest` span's
`http.target` carries the redacted path only, as before.

`code` is on the list because OAuth authorization codes travel in it, so a `?code=` your app uses for something else,
such as a discount code, is masked too.

**Migrate.** Nothing, unless you need a listed parameter in clear. `SensitiveQueryParameters` replaces the built-in list,
so name every parameter you still want masked:

```json
{
  "StepUp": {
    "SensitiveQueryParameters": [ "password", "passwd", "pwd", "secret", "client_secret", "token", "access_token",
      "refresh_token", "id_token", "api_key", "apikey", "sig", "signature", "X-Amz-Signature", "X-Amz-Credential",
      "X-Amz-Security-Token" ]
  }
}
```

To mask a parameter of your own and keep the built-in list, use `AdditionalSensitiveQueryParameters`. A blank entry in
either option fails startup. The startup report names the effective list (`sensitive query parameters ...`).

# Migrating to v10.2.0

## Factory clients log the values of visible outbound headers

**What changed.** The header Trace events of `IHttpClientFactory` clients (EventId 102 and 103) show the values of the
visible outbound headers, such as `User-Agent`, `Content-Type`, `Retry-After` and `X-Request-Id`. Until 10.1.0 every
value was logged as `*`. Every header that is not on the list, and every sensitive header, is still logged as `*`.
`WWW-Authenticate` is no longer a sensitive header, so it can be made visible. These events are written at `Trace`, so
they reach your logs only if you lowered the export level of `System.Net.Http.HttpClient` to `Verbose` and the
step-up level (`StepUpLevel`) or the Diagnostic level (`DiagnosticLevel`) is `Verbose`. See
CONFIGURATION.md, "Outbound header values".

**Why.** A failed outgoing call should show which client made it, what the upstream answered with and how to find the
call in the upstream's logs. See ADR 0048.

**Migrate.** Nothing, unless your log reviewers expect only `*`. To restore the previous output:

```json
{ "StepUp": { "VisibleOutboundHeaders": [] } }
```

The values of visible headers do not pass through `RedactionRegexes` unless `RedactLogEventProperties` is on. A client
that sets its own `RedactLoggedHeaders` keeps its choice, except that sensitive headers stay masked. A consumer's own
`ConfigureHttpClientDefaults(b => b.RedactLoggedHeaders(...))` wins over the library default only when it is registered
after `AddStepUpLogging`; registered before, the library default wins. To set one rule for every client, set
`VisibleOutboundHeaders` instead.

# Migrating to v10.1.0

## `Serilog:AuditTo` sinks sit behind the step-up

**What changed.** A sink declared in `Serilog:AuditTo` receives the same events as one in `Serilog:WriteTo`: those the
step-up exports, plus immediate events, request summaries and pre-error flushes. Until 10.0.0 it was attached to the root
logger and received every event at `Verbose`. An exception it throws now goes to Serilog's `SelfLog`; before, it reached
the code that logged.

**Why.** The `StepUp` options are the one place that decides what is logged. See ADR 0047.

**Migrate.** Nothing, unless you relied on one of the two. For a sink that must see everything, add it in code:

```csharp
builder.AddStepUpLogging((services, lc) => lc.AuditTo.File("logs/everything.log"));
```

For records that must not be lost, use `IAuditLogger<T>`.

## New startup Warning for `Serilog:MinimumLevel:Override`

**What changed.** The startup report warns about each override that hides events the library would export. The override
still works.

**Migrate.** It depends on the override:

- `Microsoft`, `Microsoft.AspNetCore` or `System` at `Warning`, usually copied from a template: remove it. With
  `FrameworkCategoryDefaults` `Recommended` (the default) the chatty framework categories already export at `Warning`
  and stay out of the pre-error buffer. The other framework categories then export `Information` during a step-up and in
  the events flushed by an error.
- Your own category at up to `Warning`: move it to `StepUp:CategoryFloors`. A held event of the category is then
  flushed by an error of its request; to keep it out of that too, list the category in `PreErrorBufferExcludeCategories`.
- A category at `Error` or `Fatal`: a floor cannot go above `Warning`, and the host does not start with one that does.
  Keep the override only if the category's warnings or errors must not be logged; they also do not start a step-up.

# Migrating to v10.0.0

The API and the behaviour change only for an application that calls `AddEncryptedSpoolAuditSink`. The updated dependencies
can ask any project to raise a direct `Microsoft.Extensions.Telemetry.Abstractions` reference (NU1605); see CHANGELOG.md.

## A full encrypted spool throws

**What changed.** When the encrypted spool is full, both `IAuditLogger<T>.AuditAsync` overloads throw
`AuditRecordDroppedException`. In 9.x they returned normally and the record was lost; only the Critical log, the
metrics and the health check said so. Those are unchanged.

**Why.** An operation without an audit record should not succeed unnoticed. See ADR 0046.

**Migrate.** Check that each audited operation may fail here: audit before the commit or inside the transaction, and
do not swallow the exception. Map it to a response, for example `503` with `Retry-After`; the section "When the
spool is full" of docs/audit-logging.md has a handler. Background work that audits sees the exception too. An application that wrapped the sink
to throw on `AuditWriteResult.Dropped` can remove the wrapper. A sink or test double that replaces or wraps the spool's
after `AddEncryptedSpoolAuditSink` follows `FullSpoolBehavior` too, so returning `Dropped` from it throws.

To keep the 9.x behaviour:

```csharp
builder.AddEncryptedSpoolAuditSink(options =>
{
    // ... the required options
    options.FullSpoolBehavior = FullSpoolBehavior.Drop;
});
```

# Migrating to v9.2.0

## A client error request logs the caller's full address

**What changed.** `ClientIpLoggingOnClientError` defaults to `Full`. A request answered with a status from 400 to 499
logs `ClientIp`, `ForwardedFor` and the four IP headers in full, plus the new `RemotePort` (and `RemoteIp` with
`TrustForwardedHeaders`), even when `ClientIpLogging` is `Off`. Requests with any other status are logged as before.

**Why.** A 4xx is the most common trace of an attack, and investigating one needs the address. The usual legal basis
is the legitimate interest in network and information security (GDPR Art. 6(1)(f), recital 49). See ADR 0044.

**Migrate.** To keep the 9.1 output, turn it off:

```json
{ "StepUp": { "ClientIpLoggingOnClientError": "Off" } }
```

With `ClientIpLogging` set to `Full`, the logs now also carry `RemotePort` on every request, and `RemoteIp` too when `TrustForwardedHeaders` is on.

## `Jti` and `Sid` skip the redaction patterns by default

**What changed.** The inbound request summary and the completion event now write `Sid`, the caller token's `sid`
claim, next to `Jti`. `RedactionExemptProperties` defaults to `["Jti", "Sid"]`, so a broad pattern (a bare UUID,
say) no longer masks either. A list you configure replaces the default.

**Why.** Both are pseudonymous correlation keys, and a masked id links nothing. See ADR 0045.

**Migrate.** To have the patterns mask them again, configure an exempt list without them, or exempt nothing:

```json
{ "StepUp": { "RedactionExemptProperties": [ "" ] } }
```

# Migrating to v9.0.0

## The client address is off by default

**What changed.** `ClientIpLogging` and `ClientIpAudit` default to `Off`. The request summary and the completion event
leave out `ClientIp` and `ForwardedFor`, audit events leave out `SourceIp`, and `X-Forwarded-For`, `Forwarded`,
`X-Real-IP` and `X-Original-For` are `[REDACTED]` in the logged `Headers`.

**Why.** A client IP address is personal data under GDPR. Logging it should be a decision, not a default.

**Migrate.** To keep the 8.x output, set both options to `Full`:

```json
{ "StepUp": { "ClientIpLogging": "Full", "ClientIpAudit": "Full" } }
```

Set either to `Prefix` to write only the network (`203.0.113.0/24`, `2001:db8:1234::/48`). The field names and the
`Minimal` short key `ip` are unchanged. An audit endpoint that validates `SourceIp` as a bare address must accept CIDR
text before you choose `Prefix` for `ClientIpAudit`.

# Migrating to v8.0.0

No option, log output or audit wire format changed. The public surface shrank to the members an application uses.

## `StepUpLoggingController` is created only by `AddStepUpLogging`

**What changed.** The public constructors, `SetSummaryLogger`, the string overload of `EmitRequestSummary` and the
`LevelSwitch` property are no longer public.

**Why.** A controller constructed outside the container shares no state with the logging pipeline, so triggering it
changed nothing. The level switch let callers set a level the controller did not know about.

**Migrate.** Resolve `StepUpLoggingController` from the container. Read the level from `CurrentLevel` instead of
`LevelSwitch.MinimumLevel`. Raise it with `Trigger()`.

## The activity sources are names, not instances

**What changed.** `StepUpLoggingExtensions.RequestLoggingActivitySource`, `ControllerActivitySource` and
`BufferActivitySource` are replaced by `RequestLoggingActivitySourceName`, `ControllerActivitySourceName` and
`BufferActivitySourceName`.

**Why.** Starting activities on the library's sources from application code mixed them into its spans. Exporting needs
only the name.

**Migrate.** Pass the name to `AddSource`, for example
`tracing.AddSource(StepUpLoggingExtensions.RequestLoggingActivitySourceName)`. The values are unchanged.

## The outbound request summary filter is always registered

**What changed.** `AddStepUpLogging` registers its `IHttpMessageHandlerBuilderFilter` whether or not
`AlwaysLogOutboundRequestSummary` is set. The filter reads the option when a client's handler pipeline is built and
adds nothing when it is off.

**Why.** The option was read once at registration, so setting it later through `services.Configure` or a
configuration source added after `AddStepUpLogging` had no effect. It now follows the options pipeline like every
other option.

**Migrate.** Nothing to do. A test that counts the registered `IHttpMessageHandlerBuilderFilter` instances sees one
more.

# Migrating to v7.0.0

## The package targets .NET 11

**What changed.** 7.0.0 ships only for `net11.0`. A project targeting `net10.0` fails restore with NU1202.

**Why.** The library now builds against the .NET 11 shared framework and Microsoft.Extensions 11.0 packages.

**Migrate.** Set `<TargetFramework>net11.0</TargetFramework>` and build with the .NET 11 SDK. A project that must stay
on .NET 10 keeps `Lukdrasil.StepUpLogging` 6.4.1. No option, log output or audit wire format changed.

From 7.4.0 the package ships for `net10.0` again, so a .NET 10 project can move from 6.4.1 to 7.4.0 without changing
its target framework.

# Migrating to v6.0.0

## `DurationSeconds` defaults to 3

**What changed.** The step-up window after an error was 180 s by default and is now 3 s.

**Why.** The pre-error buffer already exports the failing request's own events, so a long window mostly exports
`Information` from the healthy requests that follow, at a cost that grows with traffic.

**Migrate.** To keep the previous window, set it:

```json
{ "StepUp": { "DurationSeconds": 180 } }
```

## OTLP export needs `OTEL_EXPORTER_OTLP_ENDPOINT`

**What changed.** `EnableOtlpExporter` used to default to `true`, so without `OTEL_EXPORTER_OTLP_ENDPOINT` the
library exported to `http://localhost:4317`. It now defaults to whether the variable is set.

**Why.** An app that only logs to the console had to know to turn OTLP off, or it kept trying to reach a collector
that was not there.

**Migrate.** Nothing changes when the variable is set (Aspire sets it). If you export to a collector at the default
address without the variable, set the variable or the option:

```json
{ "StepUp": { "EnableOtlpExporter": true } }
```

The startup report line lists the outputs in use, so `outputs none` or a missing `OTLP` entry shows the export is off.

## `NeverStepUpCategories` replaces its default

A configured list now replaces the default `Microsoft.EntityFrameworkCore.Database.Command` entry instead of being
appended to it, and `[]` clears it. Keep the EF entry by listing it with yours. In code the property is `string[]?`
and `null` inside `configureOptions` unless configuration sets it: assign the whole list.

# Migrating to v5.0.0

v5.0.0 is a **breaking** release with two breaking changes. First, `AddStepUpLogging` no longer
assigns Serilog's static `Log.Logger`, and the step-up and step-down warnings are now written
through the bypass logger instead of the static `Log.Warning`. Second, a configured `ExcludePaths`
now replaces the built-in defaults instead of being appended to them. `Log.Logger` compiles
unchanged, and `ExcludePaths` does for configuration-only hosts, while code that reads
`ExcludePaths` sees `string[]?`. Read this even if your build is green.

## `Log.Logger` is no longer assigned by default

**What changed.** Up to v4, `AddStepUpLogging` assigned the host's logger to `Log.Logger` when the
host was built, and disposing the host called `Log.CloseAndFlush()`. It now does neither unless
`SetStaticLogger` is `true`. `UseStepUpRequestLogging` writes request completion events to the
DI `Serilog.ILogger`, so request logging keeps working either way.

**Why.** `Log.Logger` is process-global. With two hosts in one process (integration tests, a
worker next to a web host) the last host built owned every `Log.*` call, and disposing any host
closed the static logger for all of them (issue #31).

**Migrate.** Code that logs through DI `ILogger<T>` needs no change. Otherwise:

- **Static `Log.*` callers.** Either move them to DI `ILogger<T>`, or restore the old behavior:

  ```csharp
  builder.AddStepUpLogging(o => o.SetStaticLogger = true);
  ```

  or in configuration:

  ```json
  { "StepUp": { "SetStaticLogger": true } }
  ```

- **Bootstrap logger.** A `ReloadableLogger` from `CreateBootstrapLogger()` in `Log.Logger` is no
  longer reloaded or frozen by the host. It keeps its bootstrap configuration for the life of the
  process. Set `SetStaticLogger` if you relied on it becoming the host's logger.

- **`Log.CloseAndFlush()` in `Program`.** A `Log.CloseAndFlush()` / `Log.CloseAndFlushAsync()` call
  at the end of `Program` no longer closes the host's logger, only whatever `Log.Logger` holds.

## `ExcludePaths` replaces the built-in defaults

**What changed.** Up to v4, a configured `ExcludePaths` was appended to the built-in defaults
(`/healthz`, `/metrics`, `/health`). It now replaces them. The defaults apply only when
`ExcludePaths` is not configured.

**Why.** Appending left no way to log a default path, and an explicit `[]` could not turn
exclusion off (issue #32).

**Migrate.** If you configure `ExcludePaths` and still want the default paths excluded, list them:

```json
{ "StepUp": { "ExcludePaths": [ "/healthz", "/metrics", "/health", "/your/path" ] } }
```

To add paths and keep the defaults, set `AdditionalExcludePaths` instead of restating them.

**In code.** The property is now `string[]?` and is `null` inside `configureOptions` unless
configuration sets it, because the defaults are applied after the callback runs. Assign the whole
list, and do not read the old value to append to it:

```csharp
builder.AddStepUpLogging(o => o.ExcludePaths = ["/healthz", "/metrics", "/health", "/ready"]);
```

An explicit `[]` excludes nothing. Hosts that do not configure `ExcludePaths` need no change.

# Migrating to v4.0.0

v4.0.0 is a **breaking** release. It bundles four breaking changes to the audit logging contract
introduced in v3.5.0, plus three additive fields and a new opt-in sink. This guide takes one break
per section, with the exact code needed for each. Breaks 1, 2 and 4 stop the build at your call
sites; break 3 compiles, and instead throws where the registration call itself runs — not at host
start, which is where the unrelated missing-`AddStepUpLogging` prerequisite surfaces. Break 4 also
has a corner the compiler waves through — read it even if your build is already green. If you have
not adopted audit logging, none of this applies to you.

## 1. `ActorType` is now `required`

**What changed.** `AuditEvent.ActorType` defaulted to `"user"` when omitted. It is now `required`,
so every object initializer that builds an `AuditEvent` must set it.

**Why.** A default of `"user"` on an append-only record is a permanent, plausible-looking lie about
who acted whenever the actor was actually a service, an API key, or anonymous. Making it required
forces every call site to state the real actor kind once, at the only place that knows it.

**Migrate.** Supply the actor kind the call site actually knows — `"service"`, `"api-key"`,
`"anonymous"` — rather than pasting `"user"` everywhere, which would carry the old lie forward
under a new spelling:

```csharp
// Before (v3.5.0)
var evt = new AuditEvent
{
    Action = "order.cancel",
    ActorId = actorId,
    Outcome = AuditOutcome.Success
};

// After (v4.0.0)
var evt = new AuditEvent
{
    Action = "order.cancel",
    ActorId = actorId,
    ActorType = "service",
    Outcome = AuditOutcome.Success
};
```

A `with` expression over an event a factory already built needs no change — the factory sets
`ActorType`.

## 2. `Success`/`Failure`/`Denied` take `actorType` as a third parameter

**What changed.** The two-argument factories are gone; the signature is
`Success(action, actorId, actorType)`, and the same for `Failure` and `Denied`.

**Why.** Forced by break 1: with `ActorType` required, a two-argument factory could not compile
inside the library itself. It also puts the actor kind where the compiler can demand it, at the
shortest path to building an event.

**Migrate:**

```csharp
// Before (v3.5.0)
var evt = AuditEvent.Success("order.cancel", actorId);

// After (v4.0.0)
var evt = AuditEvent.Success("order.cancel", actorId, "user");
```

Read the argument order back at every migrated site — `action, actorId, actorType` is three
strings in a row, and nothing but that order stops two of them being transposed. The compiler
cannot catch a transposition, and the resulting record is permanent.

## 3. `AddAuditLogging` throws on a second sink registration

**What changed.** Calling `AddAuditLogging<TSink>()` while an `IAuditEventSink` is already
registered ahead of it — by an earlier `AddAuditLogging`, or by a direct
`services.AddSingleton<IAuditEventSink, …>()` — now throws an `InvalidOperationException`, at the
point the second registration call runs, naming the sink being added and, where known, the one
already registered. Previously the second registration silently won, and the first sink was never
audited through. The guard only sees registrations that ran before it: a direct
`AddSingleton<IAuditEventSink, …>()` called *after* `AddAuditLogging` still silently wins today,
unchanged from v3.5.0.

**Why.** A consumer following the README's own example and also calling a package's registration
method (e.g. `AddEncryptedSpoolAuditSink`) would lose one sink without a word.

**Migrate.** Register a sink exactly once. Where a test host substitutes a double for the sink
`Program.cs` already registered, drop the existing registration first:

```csharp
using Microsoft.Extensions.DependencyInjection.Extensions; // RemoveAll

// Before (v3.5.0)
builder.AddAuditLogging<RecordingAuditSink>(ServiceLifetime.Singleton);

// After (v4.0.0)
builder.Services.RemoveAll<IAuditEventSink>();
builder.AddAuditLogging<RecordingAuditSink>(ServiceLifetime.Singleton);
```

From `ConfigureTestServices`, where only the `IServiceCollection` is in reach, do the same with
`services.RemoveAll<IAuditEventSink>()` and then register the double directly — `AddAuditLogging`
is an `IHostApplicationBuilder` extension and its other registrations already ran in `Program.cs`.

## 4. `IAuditEventSink.WriteAsync` returns `AuditWriteResult`

**What changed.** `WriteAsync` returned a bare `ValueTask`; it now returns
`ValueTask<AuditWriteResult>`, an enum with `Stored` and `Dropped` (no zero member).

**Why.** A sink that deliberately discards a record under back-pressure had no way to say so: the
old contract could only express "stored" (normal return) or "failed" (exception), so a discarded
record was still counted in `audit_events_total` and still wrote a companion log — the
`rate(audit_events_total[1h]) == 0` alarm read healthy exactly while audit was being lost.

**Migrate.** End every `WriteAsync` implementation with an explicit result. This is the one break
the compiler only half-guides you through: the signature change is a compile error, but a body
ending in `return default;` compiles straight through it. `AuditWriteResult` has no zero member by
design, so that `default` throws `InvalidOperationException` naming your sink type at the first
audit write — check every implementation by eye:

```csharp
// Before (v3.5.0)
public ValueTask WriteAsync(AuditEvent auditEvent)
{
    _store.Insert(auditEvent);
    return ValueTask.CompletedTask;
}

// After (v4.0.0)
public ValueTask<AuditWriteResult> WriteAsync(AuditEvent auditEvent)
{
    _store.Insert(auditEvent);
    return ValueTask.FromResult(AuditWriteResult.Stored);
}
```

If your sink intentionally discards a record (e.g. a full write-ahead spool), return
`AuditWriteResult.Dropped` instead — this skips the companion log and moves
`audit_events_dropped_total` rather than `audit_events_total`, keeping both counters honest.

## Non-breaking additions in v4.0.0

- **`OldValues`/`NewValues`** on `AuditEvent` (`IReadOnlyDictionary<string, object?>?`). Optional,
  caller-supplied, and — like `Data` — never redacted.
- **`EventId`** on `AuditEvent`, owned by the library: a UUIDv7 (`Guid.CreateVersion7()`) is
  stamped on every `AuditAsync` call, alongside `TimestampUtc`/`TraceId`/`SpanId`, and a value set
  through a `with` expression is overwritten before the record reaches your sink. A retrying or
  spooling sink can deliver a record more than once; `EventId` is what lets the receiver
  deduplicate. No source change is required, but every record now carries an identifier your sink
  and its store did not see before; take it as the deduplication key. Caller-controlled
  idempotency (a retried business operation deliberately reusing one `EventId`) is not
  expressible, by design: it would let a receiver silently discard a repeated record as a
  duplicate, which is the same silent audit loss the library exists to prevent.
- **`audit_events_dropped_total`** counter under the `StepUpLogging.Audit` meter. It moves only
  when a sink returns `AuditWriteResult.Dropped` (break 4); `rate(audit_events_dropped_total[1h])
  > 0` is an alarm in its own right, separate from the existing `audit_events_total`/
  `audit_write_failures_total` pair.
- **`EncryptedSpoolAuditSink`**, an opt-in sink registered via `AddEncryptedSpoolAuditSink`. It
  spools audit records to disk write-ahead and drains them to a configured endpoint, encrypting
  each payload through an `IAuditPayloadEncryptor` port your application implements and supplies.
  Nothing changes if you do not call it.

---

# Migrating to v3.0.0

v3.0.0 is a **breaking** release. It bundles five breaking behavior changes plus several
non-breaking security and correctness fixes. This guide covers each break with the exact
config/code needed to restore the old behavior (or why you should not). If you are already
on v2.x, read this section first, then the v2.0.0 section below only if upgrading from v1.

## 1. `ClientIp` no longer trusts `X-Forwarded-For`

**What changed.** In v2, `ClientIp` on a request summary was taken from the first entry of
the `X-Forwarded-For` (XFF) header, falling back to the direct connection address. In v3,
`ClientIp` comes from `HttpContext.Connection.RemoteIpAddress` by default and **ignores XFF**.

**Why.** `X-Forwarded-For` is client-supplied and trivially spoofable. Trusting it
unconditionally lets any caller forge the logged client IP. Correctly resolving the real
client address behind a proxy is the job of ASP.NET Core's `ForwardedHeadersMiddleware`,
which validates against known proxies — the library cannot guess your proxy topology.

**Restore v2 behavior (only behind a proxy you control):**

```json
{
  "StepUp": {
    "TrustForwardedHeaders": true
  }
}
```

Prefer the correct fix instead: configure `ForwardedHeadersMiddleware` so
`Connection.RemoteIpAddress` already reflects the real client, and leave
`TrustForwardedHeaders` at its default `false`:

```csharp
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor,
    // Restrict to your proxies — do NOT leave KnownNetworks/KnownProxies empty in production.
});
```

## 2. New `ForwardedFor` field on request summaries

**What changed.** When the `X-Forwarded-For` header is present, request summaries now carry
an additional `ForwardedFor` property (redacted through `RedactionRegexes`). It is absent
when the header is not present. This is independent of `TrustForwardedHeaders`: you always
see the raw forwarded chain (redacted) for diagnostics, separately from the trusted
`ClientIp`.

**Action.** None required. If you have downstream log schemas or dashboards that reject
unknown fields, add `ForwardedFor` (string, optional) to them.

## 3. `MaxBodyCaptureBytes <= 0` now fails at startup

**What changed.** In v2 a non-positive `MaxBodyCaptureBytes` silently disabled body capture
and logged `[UNAVAILABLE]` for every request body. In v3 it fails fast at startup via
`ValidateOnStart`, throwing `OptionsValidationException`.

**Why.** A misconfigured cap that silently drops all bodies is a debugging trap. Failing at
startup surfaces the mistake immediately.

**Action.** If you set `MaxBodyCaptureBytes` to `0` (or negative) to turn body capture off,
use the dedicated switch instead:

```json
{
  "StepUp": {
    "CaptureRequestBody": false
  }
}
```

## 4. Request bodies captured for failing (5xx) requests before step-up engages

**What changed.** In v2, a request body was captured only while step-up was already active.
The request that itself *triggered* step-up raced the async trigger channel and usually
logged no body. In v3, the body is also captured when the response status is `>= 500`, even
if step-up has not engaged yet.

**Why.** The request that caused the error is the most valuable one to inspect, and it was
precisely the one whose body went missing.

**Action.** None required — but expect captured bodies on 5xx requests that previously logged
none. Redaction still applies. If body volume is a concern, tune `MaxBodyCaptureBytes` or
disable capture.

## 5. `jti` and `User-Agent` now pass through redaction

**What changed.** The JWT `jti` claim and the `User-Agent` value on request summaries are now
run through `RedactionRegexes` like every other request-derived field.

**Why.** Consistency — no user-supplied value should bypass redaction (see CLAUDE.md).

**Action.** None required unless one of your redaction patterns matches a legitimate
`User-Agent`/`jti` substring, in which case that field will show `[REDACTED]`. Narrow the
pattern if so.

## Non-breaking fixes in v3.0.0

You do not need to change anything for these, but they change observable behavior:

- **Body redaction before truncation.** Request bodies are redacted *before* being truncated
  to `MaxBodyCaptureBytes`, so a secret straddling the byte boundary can no longer leak its
  prefix.
- **Linear-time redaction.** Patterns compile with `RegexOptions.NonBacktracking` (guaranteed
  linear time), falling back to `Compiled` only for lookaround/backreference patterns. The
  100 ms timeout and the fail-closed `[REDACTION-ERROR]` sentinel are unchanged.
- **OTLP env-var decoding.** `OTEL_EXPORTER_OTLP_HEADERS` and `OTEL_RESOURCE_ATTRIBUTES`
  values are percent-decoded per the OTel spec, so `Authorization=Basic%20...` reaches the
  collector intact.
- **No double-export of summaries.** Request-summary events are no longer duplicated through
  the pre-error buffer flush.
- **`reloadOnChange` restored.** `Serilog:MinimumLevel:Override` honours `reloadOnChange`
  again — the config split now wraps the live `IConfiguration` instead of snapshotting it.
- **One redaction span per request** instead of one `ApplyRedaction` activity per redacted
  field.

## New options in v3.0.0

All three are backward compatible (their defaults preserve v2 semantics except where a break
above applies):

| Option | Default | Description |
|---|---|---|
| `TrustForwardedHeaders` | `false` | When `true`, `ClientIp` is taken from the first `X-Forwarded-For` entry (v2 behavior). Only enable behind a proxy you control with `ForwardedHeadersMiddleware`. |
| `MaxContinuousStepUpSeconds` | `0` (disabled) | Upper bound, in seconds, on a single continuous step-up window. When exceeded the level is forced back to `BaseLevel` and a cooldown opens. `0` disables the cap. Must be `0` or `>= DurationSeconds`. |
| `StepUpCooldownSeconds` | `300` | Seconds during which triggers are ignored after the cap forces a step-down. Ignored when the cap is disabled. |

**Bounding sustained step-up cost:**

```json
{
  "StepUp": {
    "MaxContinuousStepUpSeconds": 900,
    "StepUpCooldownSeconds": 300
  }
}
```

This forces a step-down after 15 continuous minutes of elevated logging and then ignores new
triggers for 5 minutes. Note the security caveat (ADR 0010): an attacker pacing triggers
outside the cooldown still obtains sustained verbosity at a reduced duty cycle —
collector-side sampling/quota remains the backstop.

---

# Migrating to v2.0.0

v2.0.0 is a **breaking** release. It bundles three breaking changes plus several
non-breaking fixes. This guide covers each break with before/after code.

## 1. `enableConsoleLogging` parameter removed

Console logging is now driven **solely** by `StepUpLoggingOptions.EnableConsoleLogging`.
The `enableConsoleLogging` parameter was removed from both `AddStepUpLogging(...)` overloads.

**Before (v1):**

```csharp
builder.AddStepUpLogging(
    configureOptions: opts => opts.CaptureRequestBody = true,
    enableConsoleLogging: true);
```

**After (v2):**

```csharp
builder.AddStepUpLogging(opts =>
{
    opts.CaptureRequestBody = true;
    opts.EnableConsoleLogging = true;
});
```

You can also set it from configuration: `"StepUp": { "EnableConsoleLogging": true }`.

## 2. `configure` delegate signature changed

The `configure` overload's delegate changed from
`Action<HostBuilderContext, IServiceProvider, LoggerConfiguration>` to
`Action<IServiceProvider, LoggerConfiguration>`.

The old first argument was a **fake** `HostBuilderContext` synthesized internally with a
null `Configuration` and null `HostingEnvironment` — touching either threw a
`NullReferenceException`. It has been removed. Resolve `IConfiguration` /
`IHostEnvironment` from the `IServiceProvider` instead.

**Before (v1):**

```csharp
builder.AddStepUpLogging((ctx, sp, lc) =>
{
    // ctx.Configuration / ctx.HostingEnvironment were null here (NRE risk)
    lc.WriteTo.Console();
});
```

**After (v2):**

```csharp
builder.AddStepUpLogging((sp, lc) =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var env = sp.GetRequiredService<IHostEnvironment>();
    lc.WriteTo.Console();
});
```

## 3. Config `Serilog:WriteTo` sinks now respect the step-up LevelSwitch

Previously a `Serilog:WriteTo` sink declared in `appsettings.json` attached to the
**Verbose root**, so it exported **everything at Verbose, permanently**, bypassing the
step-up `LevelSwitch` entirely — the opposite of the library's purpose.

In v2 those config-declared sinks are attached to the **step-up-gated inner logger**.
They now honor `BaseLevel` / `StepUpLevel` like the library's own sinks: below the current
switch level, events are dropped; once an error steps the level up, they flow through.

If you relied on a config `WriteTo` sink exporting **everything, always** from the root,
switch to the bypass routes, which export independently of the LevelSwitch:

- Mark events `IsImmediate = true` (or use the immediate-logging extension methods) to
  send them straight to the bypass sinks regardless of level.
- Mark events `IsRequestSummary = true` (e.g. via `AlwaysLogRequestSummary`) for
  always-on request summaries.

Otherwise, accept that those sinks now gate with step-up — which is the intended,
least-surprise behavior.
