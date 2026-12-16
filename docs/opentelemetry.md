# OpenTelemetry activities and metrics

Part of the [Lukdrasil.StepUpLogging](../README.md) documentation.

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
