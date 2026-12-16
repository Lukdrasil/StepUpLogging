# Category control

Part of the [Lukdrasil.StepUpLogging](../README.md) documentation.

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
