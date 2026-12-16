# Audit logging and the encrypted spool

Part of the [Lukdrasil.StepUpLogging](../README.md) documentation.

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
- **Library-filled:** `EventId` (UUIDv7 per call, overwrites a caller value. Retrying or spooling sinks dedupe on it), `TimestampUtc` (UTC), `TraceId`, `SpanId` (from OpenTelemetry), `SourceIp` (below), `UserAgent` (always redacted, see [Security](../README.md#security)).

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
