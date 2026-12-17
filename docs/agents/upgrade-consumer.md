# Upgrade Lukdrasil.StepUpLogging in a consuming repository

Paste this prompt into an agent that runs in a repository consuming the NuGet package `Lukdrasil.StepUpLogging`. It
upgrades the package, or adds it to an app that already logs through Serilog or `Microsoft.Extensions.Logging`, and
then proves the **single writer** rule:

> Every log record leaves the process exactly once, written by the StepUp pipeline, with no secret in it.

Fill in the target version, or let the agent take the latest stable version from nuget.org.

---

You are upgrading `Lukdrasil.StepUpLogging` in this repository to version `<TARGET>` (latest stable on nuget.org if
not given). Work through the steps in order. Each step ends on its completion criterion; do not start the next step
before it holds. Report at the end in the format of step 7.

## Sources

The library's documents at the target version are the single source of truth. Read them from the tag
`v<TARGET>` of https://github.com/Lukdrasil/StepUpLogging (raw files under
`https://raw.githubusercontent.com/Lukdrasil/StepUpLogging/v<TARGET>/`):

- `MIGRATION.md`: one section per version with a breaking or behaviour change and what to do about it.
- `CHANGELOG.md`: every change per version.
- `README.md`: setup, defaults, redaction, Aspire, and an index of the `docs/` pages.
- `docs/request-logging.md`, `docs/category-control.md`, `docs/hosting.md`: request logging, category options, workers and command-line tools.
- `CONFIGURATION.md`: every `StepUp` option.

## 1. Inventory

Find every project that references the package or logs, and record for each:

- the current package version (`PackageReference`, `Directory.Packages.props`, central package management);
- every logging registration: `AddStepUpLogging`, `UseSerilog`, `AddSerilog`, `Log.Logger =`,
  `CreateBootstrapLogger`, `CreateLogger`, `UseSerilogRequestLogging`, `Configure<RequestLoggingOptions>`,
  `builder.Logging.Add*` (`AddConsole`, `AddJsonConsole`, `AddDebug`, `AddEventLog`, `AddOpenTelemetry`, `AddApplicationInsights`,
  any third-party provider), `ClearProviders`, `AddHttpLogging`/`UseHttpLogging`, `AddW3CLogging`;
- the OpenTelemetry registration: `AddOpenTelemetry`, `UseOtlpExporter`, `AddOtlpExporter`, and whether it sits in
  a shared `ServiceDefaults` project (Aspire);
- the configuration: the `Serilog` and `StepUp` sections (or `SerilogStepUp`, the name up to 10.3.0) and the `Logging` section in every
  `appsettings*.json`, environment-specific files, Helm values, Compose files, Kubernetes manifests and launch
  profiles, and the `OTEL_*` and `StepUp__*` / `SerilogStepUp__*` / `Serilog__*` environment variables;
- every place that logs request data or secrets itself: `EnrichDiagnosticContext`, `LogContext.PushProperty`,
  `BeginScope`, `{@...}` destructuring of requests, headers, tokens or bodies, exception messages built from input.

**Done when** every project, registration, config file and environment variable above is listed with its path and
line.

## 2. Plan the version path

Read the `MIGRATION.md` sections for every version after the current one up to `<TARGET>`, oldest first. List every
item that applies to this repository, with the file it touches. An item applies when the repository uses the API,
option, default or behaviour it names. A major version that changes the target framework (`net10.0`, `net11.0`)
decides whether the upgrade is possible at all: stop and report if the projects cannot move.

**Done when** every `MIGRATION.md` section in the range is listed as applied, not applicable (with the reason), or
blocking.

## 3. Upgrade and apply the migration items

Update the package reference (and the central version, if used), then apply each item from step 2. Build with
warnings as errors if the repository does, and run its tests.

**Done when** the solution builds and its existing tests pass.

## 4. Make StepUp the only writer

`AddStepUpLogging` replaces the host's `ILoggerFactory` with its Serilog pipeline and writes to no
`Microsoft.Extensions.Logging` provider. Everything else that writes logs must go. Apply each rule to every host
(web apps, workers, tools, test hosts):

1. **One Serilog registration.** Remove `UseSerilog(...)`, `AddSerilog(...)` and any `LoggerConfiguration` that
   builds the host logger. `AddStepUpLogging()` is the only one. A Serilog registration made after it replaces the
   StepUp pipeline completely. From 10.3.0 a started host then fails with an `InvalidOperationException` that names
   the cause: a web app in `UseStepUpRequestLogging()`, a worker or tool host at `StartAsync` (or `Run`). The worker
   check is a hosted service registered by `AddStepUpLogging()`, so a hosted service registered before it starts
   first and runs on the replaced pipeline until the check throws. A host that
   is built but never started, such as a tool that only resolves services from `host.Services`, is not checked:
   confirm by reading its code that `AddStepUpLogging()` is its last Serilog registration.
2. **One request middleware.** Remove `UseSerilogRequestLogging(...)` and `Configure<RequestLoggingOptions>`. Call
   `UseStepUpRequestLogging()` once, right after `builder.Build()`, before `UseStaticFiles`, `UseRouting` and
   authentication. A kept Serilog request middleware writes a second completion event per request, and its
   `EnrichDiagnosticContext` writes whatever it collects (headers, query, body) unredacted. Move any field you
   still need to the StepUp options (`CaptureRequestBody`, `RequestSummaryDetail`, `AdditionalVisibleOutboundHeaders`
   and the other request options in `CONFIGURATION.md`), never to a custom enricher. From 10.3.0 the library writes
   one Warning naming `UseSerilogRequestLogging` the first time a foreign completion event (one it did not write)
   reaches its pipeline. It cannot see one written to a static `Log.Logger` it does not own (`SetStaticLogger`
   false, the default), so the code search is the check, the Warning only a backstop.
3. **No bootstrap or static logger on an output.** Remove `CreateBootstrapLogger()` and `Log.Logger = ...` that write
   to the console or a file; they write before the host exists, outside the pipeline, in their own format. If static
   `Log.*` calls remain, set `StepUp:SetStaticLogger` to `true` so they go through the pipeline.
4. **Outputs from the options, once.** The library owns the OTLP, console and file outputs: OTLP from
   `OTEL_EXPORTER_OTLP_ENDPOINT`, console from `StepUp:EnableConsoleLogging`, file from the `logFilePath`
   argument of `AddStepUpLogging`. Remove a
   `Serilog:WriteTo` (or `WriteTo.*` in code) entry that duplicates one of them: a `Console` sink next to
   `EnableConsoleLogging`, an `OpenTelemetry` sink next to the OTLP export, a `File` sink on the library's file path.
   Look under `Serilog:AuditTo` too, and inside the `Args:configure` list of a wrapper sink such as `Async`: a
   `Console` wrapped in `Async` duplicates the console output just the same. The startup Warning follows only
   `Args:configure`: look inside `Args:configureLogger` (the `Logger` sink), `Args:configureSink` (`Conditional`) and
   any other wrapper yourself. Keep a `Serilog:WriteTo` sink only for a destination the library does not cover; it
   sits behind the step-up level.
   A sink added in code through the `configure` parameter of `AddStepUpLogging` is different: it sits on the root, so
   it receives every event at every level whatever the step-up state, exception text unredacted, and no startup
   Warning sees it. Move it to `Serilog:WriteTo`, or remove it if it duplicates a library output.
5. **No other provider and no other HTTP logger.** Remove `builder.Logging.AddConsole/AddOpenTelemetry/...` and
   `AddHttpLogging`/`UseHttpLogging`/`AddW3CLogging`. In an Aspire `ServiceDefaults`, delete the
   `builder.Logging.AddOpenTelemetry(...)` block, keep `ConfigureOpenTelemetry()` for traces and metrics, and call
   `AddStepUpLogging()` after it.
6. **Level settings in one place.** Move levels from `Serilog:MinimumLevel` and `Logging:LogLevel` to the StepUp
   options (`BaseLevel`, `StepUpLevel`, `CategoryFloors`, `NeverStepUpCategories`). Keep a
   `Serilog:MinimumLevel:Override` only to silence a source completely, and read the startup report Warning about
   it.
7. **Redaction for what the app logs itself.** Add a `RedactionRegexes` pattern for every secret format the inventory
   found (tokens, keys, card numbers, personal identifiers), and set `RedactLogEventProperties: true` when
   application code logs such values as properties or puts them in exception messages. The library applies the
   patterns to the request path, query, headers, route values and body by default. With the flag on it also applies
   them to every property, nested values in destructured objects, sequences, dictionary values and `ExceptionDetail`
   included, and to the message, stack trace and full text of a logged exception. It never redacts message template
   text or dictionary keys. An exception with a match is exported with the type
   `Lukdrasil.StepUpLogging.RedactedException`, the original type name at the start of its text: adjust a dashboard
   or alert that groups by `exception.type`. Rewrite each call site that puts a secret in the template text or a
   dictionary key: log an identifier instead of the secret.
8. **Sensitive query parameters.** From 10.3.0 the values of the built-in sensitive query parameters (`password`,
   `token`, `access_token`, `client_secret`, `api_key`, `code`, `sig` and the others listed in `CONFIGURATION.md`) are
   masked as `[REDACTED]` in every query the library logs for an inbound request, with no pattern configured. Add
   the app's own secret parameter names to `AdditionalSensitiveQueryParameters`. If the app uses `code` or another
   listed name for a value that is not secret and must stay visible, set `SensitiveQueryParameters` to the full list
   without it; that option replaces the built-in list. The list covers only the queries the library writes. A query
   the app logs itself, such as `Request.QueryString` passed to a `{Query}` property, is covered only by
   `RedactionRegexes` with `RedactLogEventProperties` on: add a pattern for each sensitive parameter such a call site
   logs, or stop logging the query.

**Done when** a search for each API named in rules 1 to 5 finds only `AddStepUpLogging` and `UseStepUpRequestLogging`,
or a kept `Serilog:WriteTo` sink with a stated reason, and every secret-logging call site from step 1 is rewritten or
covered by a pattern or the sensitive query parameter list.

## 5. Prove the single writer rule

Run every host the way it runs in production, with every output it uses turned on, and capture each one:

- stdout and stderr;
- every log file;
- every OTLP request: point `OTEL_EXPORTER_OTLP_ENDPOINT` at a local capture endpoint (a minimal HTTP listener that
  stores each request body; set `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf`), and decode or grep the logs, traces and
  metrics bodies;
- any other destination a kept `Serilog:WriteTo` sink writes to.

Seed **canaries**: unique fake secrets (for example `CANARY-TOKEN-7f3a`, `CANARY-PW-91c2`, `4111111111111111`) that
appear nowhere else. Send requests that carry them in an `Authorization` header, a `Cookie`, an `X-Api-Key`, the query
string (as `password`, `token` and an app-specific parameter), a JSON body, a route value, and through every app code
path that logs request data. Make one request fail with a 500 and one with an unhandled exception whose message
carries a canary, so the step-up and the pre-error buffer flush run. Make one outbound `HttpClient` call with an
`Authorization` header. Start every worker and tool host too: each must start, because a replaced pipeline stops it
at startup. Then check, per output:

1. **No secret.** No canary appears in any output, traces and metrics included, exception text (`@x`,
   `ExceptionDetail`, OTLP `exception.message` and `exception.stacktrace`) included. For each hit, name the output,
   the property and the writer.
2. **No duplicate.** Each logical event appears once per output: one completion event per request, one startup report,
   one record per application log call. Count by message template and trace id.
3. **One writer.** Every record comes from the StepUp pipeline: the first record is the `StepUp logging: ...` startup
   summary, and no other writer's lines appear (plain-text bootstrap lines, MEL console formatting, a second JSON
   shape). In OTLP, every log record has the same resource and scope as the StepUp records.
4. **Gating holds.** Before the first error only `BaseLevel` and above is exported. After the error,
   `StepUpLevel` and above is exported for `DurationSeconds`, plus the held events of the failing request.
5. **Every line parses** in a JSON output.
6. **Startup report clean.** Read the startup summary and every startup Warning: unknown keys, options with no
   effect, overrides that hide events, duplicate outputs (nested and `Serilog:AuditTo` entries included). Check that
   the summary's `sensitive query parameters` list masks every secret parameter the app receives. No Warning naming
   `UseSerilogRequestLogging` may appear while requests are served. Fix or justify each one.
7. **No known leak source left.** The library cannot detect these, and its simulations found each of them leaking
   canaries or writing duplicates. Check each one explicitly, and remove the source as the named rule says:
   - **A kept Serilog request middleware on a logger the library does not own** (rule 2). Look for a second
     completion line per request (`HTTP {RequestMethod} {RequestPath} responded ...`) on stdout or in a file, in a
     shape other than the StepUp records. It carries headers, query and exception dumps unredacted, and the
     foreign completion Warning never appears for it.
   - **A bootstrap or static logger** (rule 3). Any line before the `StepUp logging: ...` summary, or a plain-text
     line after it.
   - **A sink the startup check does not see** (rule 4): one added through the `configure` parameter, or one nested
     under `configureLogger`, `configureSink` or another wrapper. Look for records outside the step-up gating, or
     twice in one output.
   - **Values the app logs itself without a pattern** (rules 7 and 8): a query or header the app copies into its own
     property, a `LogContext.PushProperty` or `BeginScope` value, a destructured object, an exception message. Seed a
     canary through each such call site and confirm it is redacted, which needs a `RedactionRegexes` pattern and
     `RedactLogEventProperties: true`.
   - **Secrets the library never redacts** (rule 7): message template text and dictionary keys, and exception text
     while `RedactLogEventProperties` is off. Rewrite each call site.

**Done when** all seven checks hold for every host and every output, with the evidence (command, output file, counts)
recorded.

## 6. Keep it proven

Add the cheapest lasting form of step 5 the repository supports: an integration test that starts the host with a
capturing configuration, sends a canary request, and asserts no canary and exactly one completion event in the
captured output. Prefer the repository's existing test host setup.

**Done when** the test fails if `UseSerilogRequestLogging` is added back, and passes on the upgraded code.

## 7. Report

1. Versions: from, to, and the `MIGRATION.md` items applied or skipped with the reason.
2. Changes per file.
3. The removed writers (step 4) and any kept `Serilog:WriteTo` sink with its reason.
4. The step 5 results per host and output: secrets, duplicates, writers, gating, parsing, startup Warnings.
5. Anything left open: a secret the library cannot redact (message template text, a dictionary key, exception text
   while `RedactLogEventProperties` is off) that needs a code change you did not make, a host that is never started
   and so not checked for a replaced pipeline, and anything that blocked the upgrade.
