# Pre-error buffering, immediate logging and manual control

Part of the [Lukdrasil.StepUpLogging](../README.md) documentation.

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
7. **Framework categories**: With `FrameworkCategoryDefaults` `Recommended` (default), Hosting, Routing, `HttpClient`, EF Core commands and other framework categories are not held below `Warning` either. See [Framework category defaults](category-control.md#framework-category-defaults).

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
