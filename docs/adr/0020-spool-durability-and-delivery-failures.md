# ADR 0020 — Write-ahead spool: fsync per record, and no failure mode that loses audit quietly

- Status: Accepted
- Date: 2026-08-13
- Issue: #22 (Part B)

## Context

Every audit record is written to disk encrypted before it is sent, and deleted only once the
receiving service that holds the private key (app2) confirms it is durably stored. That ordering
is the point of the package: a record that exists only in memory is lost on a crash, and a spool
path that runs only on failure never runs in normal operation and therefore rots unnoticed.

The design's failure modes all share one property — each has a cheap variant that keeps the
application running by losing audit silently. This ADR rejects every one of them.

## Decision

1. **`WriteAsync` returns only once the record is durably on disk** — flushed to the device, not
   merely to the OS page cache. One fsync per audit write, synchronously on the business path.
   - > **Amended (2026-10-07, issue #69):** the fsync per record stays, but writes no longer wait
     for one another's. The sink used to hold one process-wide gate across the capacity check, the
     write and the bookkeeping, so concurrent writers queued behind a single fsync. Now room is
     reserved under the capacity tracker's own short lock, and the write, fsync and rename run
     outside any gate, so writers overlap in their fsyncs. The cap stays exact because every
     reservation counts against it until its record lands or its write fails.
   - > **Amended (2026-12-03, group commit):** one fsync now covers many records. A write that
     finds no fsync in flight is committed at once on its caller's path, alone, exactly as before.
     The writes that arrive while an fsync runs queue, and the next fsync writes all of them (at
     most 256) to one group file; then the one after that takes whatever queued meanwhile. One
     fsync is in flight at a time, so #69's overlapping fsyncs are gone. The guarantee does not
     change: no `WriteAsync` returns before the fsync that covers its own record, a failed fsync
     fails every caller in its group, and there is no asynchronous or "fsync later" mode. Why: on
     btrfs every fsync of a new file also writes the filesystem's log tree, about 80 KB for a
     2.5 KB record measured on a LUKS-backed btrfs laptop disk, so a host writing one record per
     request wrote about 85 KB per request and its p99 grew with every other writer on the disk.
     Measured on that disk with 64 writers over 5 s: 4,990 instead of 20,869 bytes written per
     record, 51,026 instead of 12,512 records per second, and a p99 of 2.9 ms instead of 19.4 ms;
     with 200 MB/s of other writes on the disk, a p99 of 4.5 ms instead of 21.5 ms. A lone writer
     keeps its cost (p99 0.6 ms, one fsync per record).

2. **Records are written to a `.tmp` file and atomically renamed** into place. The drain worker
   sees only complete files; a `.tmp` left by a crash is handled at start-up. A `.tmp` that still parses as a whole envelope is instead promoted to its `.env` name — the directory entry for its rename is not fsynced, so a power loss can revert the rename alone and leave a complete record behind under its old name, and that record was already durable. An unparseable `.tmp` is deleted. Without this, a crash
   mid-write leaves truncated content that the drain worker would treat as a poisoned record.
   - > **Amended (2026-12-03, group commit):** a group is written the same way, to
     `{first record's name without .env}.{count}.tmp`, fsynced, and renamed to
     `{first record's name without .env}.{count}.grp`. At start-up a `.tmp` that parses as one
     whole envelope is promoted to `.env` as before, one that parses as several whole envelopes is
     promoted to the `.grp` name for that count, and one that does not parse whole is deleted: no
     caller in a group is told its record is stored before the whole group is on the device.

3. **One file per record**, named `{createdUtc:yyyyMMddTHHmmssfffffffZ}-{eventId}.env`, so
   lexicographic order is chronological order and two records in the same tick cannot collide.
   - > **Amended (2026-12-03, group commit):** records committed by one fsync share one `.grp`
     file: their envelopes, each exactly the bytes its own `.env` file would hold, concatenated with
     nothing between them. The record count is in the name, so the capacity tally counts a group's
     records and bytes from a directory listing, and a group whose contents do not match its name
     is corrupt as a whole. The name sorts by its first record, so the drain still reads oldest
     first to within one group. The drain delivers each record of a group on its own, with its own
     bytes, exactly as if it had its own file. A delivered record is marked in memory, and the file
     is deleted, and its room freed, with the last of its records; a rejected one is copied alone,
     flushed, to `dead-letter/` under the `.env` name it would have had. A record spooled alone
     still gets its own `.env`, so spools written by 9.2.0 read unchanged. 9.2.0 does not read
     `.grp` files: drain the spool before going back to it.

4. **Serialization happens first, inside the sink's `WriteAsync`**, before encryption and before
   touching the disk, and a configurable cap bounds the serialized payload. A value that cannot be
   serialized, or a runaway `Data` dictionary, fails there — attributed to the call site rather
   than surfacing later as an encryption or disk error. The check is *not* in core's `AuditAsync`:
   ADR 0016 D3 does not let core assume its sink serializes to JSON, and promoting the check to
   core later is additive whereas removing it would be breaking.

5. **Spool caps**, per issue #22 B5: at ≥ 50 % of cap the health check reports the configured
   `SpoolWarnStatus` (default `Unhealthy`, overridable) including the overall status, and logs
   ERROR. Already-spooled records are never dropped or rotated out. At 100 % of cap the health
   check reports `SpoolFullStatus` (default `Unhealthy`), configurable separately from
   `SpoolWarnStatus` so an instance actively dropping records cannot look merely `Degraded`
   unless the operator explicitly chose that.
   - > **Amended (2026-10-07, issue #69):** the cap check is reserve-before-write: a write asks the
     tracker for room for its own bytes and record, and is admitted or dropped from a tally that
     counts what is on disk plus what is reserved. That tally only errs high (a failed write is
     counted as landed, a release that overlaps a measure is ignored, files deleted behind the
     process's back are not seen), never low, so the cap is never exceeded. A spool found full is
     measured against the disk again at most once per `SpoolFullRecheckInterval` (default 1 s),
     not on every write, so a refused write no longer scans the directory. The drain worker's
     deletes release their room at once.
   - > **Amended (2026-10-08, issue #71):** a full or half-full spool is not the only way the drain
     shows it is stuck: one record the receiver keeps answering `503` for, or one file that stays
     locked, holds every record behind it while the spool is nowhere near its cap. The
     `audit_spool_oldest_age_seconds` gauge reports how long the oldest record the worker is
     waiting on has waited, in whole seconds, 0 for an empty spool and for a creation instant in
     the future (clock skew). The worker records that instant per drain step in a singleton
     (`SpoolHead`) the gauge and the health check read, so neither scans the spool; a record whose
     file is corrupt or unreadable is aged by the instant in its file name. The health check gains
     a fourth signal, off by default: with `OldestRecordMaxAge` set, an oldest record older than it
     (`age > max`) reports `OldestRecordStatus` (default `Degraded`, as with `UnreachableStatus` no
     record is lost yet). It is independent of the other signals and the worst one wins. There is
     no default age because the right one depends on how long the receiver may be down for.
   - > **Amended (2026-11-27, ADR 0041):** `SpoolHead` is no longer set by the worker per drain step. It is
     part of the `Spool` module, which moves it as the drain reads and settles records: the oldest record a
     read handed out and nothing removed or set aside. The gauge and the health signal are unchanged except
     while a rejected batch is redelivered record by record: the age now follows the record the drain
     stopped on, where it kept the batch's first record until the next cycle (ADR 0041 D3).

6. **At 100 % of cap the new record is dropped**, logged at Critical and counted — `WriteAsync`
   returns `AuditWriteResult.Dropped` (ADR 0018 D6) rather than throwing, so core neither counts it
   as written nor emits a companion log for it, and ADR 0016 D7's invariant survives intact.
   This package is not carving out an exception — ADR 0018 D6 made "I did not store this" part of
   the core contract, and this is the one condition under which this sink uses it.
   **Why dropping is the right answer here rather than throwing:** throwing would mean a long app2
   outage fills the spool and from that moment *every audited operation in the application fails*
   — the service outage that issue #22's cap section exists to prevent. The trade it describes is
   "bounded, loud, visible loss" of records, not loss of the service. The loss is not silent: the
   health check has already been Unhealthy since 50 %, every drop logs Critical, and a counter
   tracks it.
   - > **Amended (2026-10-07, issue #69):** "every drop logs Critical" becomes "every drop is
     reported at Critical, at a bounded rate". The first drop of each `SpoolFullRecheckInterval`
     window is logged by `EventId`; the drops after it in that window are counted and reported as
     one Critical summary (how many, the first and last `EventId`) when the next window's first
     drop arrives, when a record is stored again, or when the sink is disposed. No drop goes
     unreported, and the counter still counts each one. Fifty drops used to be fifty log lines
     written on the business path of a host that is already struggling.
   - > **Amended (2026-12-15, ADR 0046):** the call site now hears of the drop by default: `AuditAsync` throws
     `AuditRecordDroppedException` for the dropped record. `FullSpoolBehavior = Drop` restores the quiet return
     argued for above. The sink still returns `Dropped`, the log and the counters are the same, and core throws
     only after it has counted the drop.

7. **A permanently rejected record is dead-lettered, loudly.** The delivery contract is ours to
   define (app2 conforms to it): `POST {base}/audit` with one envelope per request; **2xx** means
   the record is durably stored; **exactly `400`, `409`, `413`, `415`, `422` are a permanent
   rejection** — each indicts the record itself (malformed body, a conflicting version, an
   oversized payload, an unsupported media type, an unprocessable value) and retrying cannot fix
   it; **every other response — 3xx, `401`/`403`/`407`, `404`/`405`, `408`, `429`, 5xx, network
   faults, and timeouts — is transient** and stays in the spool for retry with backoff, even
   though some of those look permanent in the moment (an expired credential, a receiver
   mid-rollout answering `404`): under the old rule one expired credential would walk the entire
   spool into dead-letter at machine speed; a config outage must never consume the records
   produced during it. On a permanent failure the record is moved to `dead-letter/` beside the
   spool — never deleted — logged at **Critical**, and counted. The queue then continues. A
   non-empty `dead-letter/` makes the health check **Unhealthy, including the overall status**.
   This is a receiver verdict about a record it was actually sent; a record that cannot be read
   from disk after bounded retries is dead-lettered as unreadable — distinct from receiver
   rejection: the endpoint is never contacted, so it never counts against the endpoint's own
   reachability signal, only against the drain worker's own failure counter. Two further routes
   lead to `dead-letter/` without the receiver being contacted at all: a spool file that cannot
   be parsed (corrupt), and a file that cannot be read after a bounded number of drain cycles
   (`UnreadableRetryLimit`) — an unbounded read-retry would recreate the head-of-line blocking
   this decision rejects.
   - > **Amended (2026-10-07, issue #69):** the worker posts the stored bytes unchanged, as
     `application/json; charset=utf-8` with a `Content-Length` (it used to re-serialize the
     envelope and send it chunked); the body, media type and URI the receiver sees are the same.
     With `DeliveryBatchSize` above 1 (default 1, range 1 to 1024) a run of records goes as one
     JSON array to `POST {base}/audit/batch`; a run of one still goes to `/audit`, so the default
     is wire-identical. The batch is one delivery: **2xx** deletes every record in it, a transient
     answer deletes none and stops the cycle (the receiver must store a batch whole or reject it
     whole, and deduplicates on `eventId` as before), and a permanent rejection redelivers the
     records one by one to `/audit`, so only the record the receiver rejects on its own is
     dead-lettered. A corrupt or unreadable file closes the batch before it and is handled alone.
     `DeliveryTimeout` covers the whole batch request. A 15 ms round trip then costs a batch, not
     a record: the receiver's latency, not the disk, bounded the drain.
   - > **Amended (2026-10-08, issue #71):** two additions, neither changing a status code's
     outcome. First, `audit_spool_dead_lettered_total` carries a `reason` tag, `rejected` (the
     receiver refused it), `corrupt` (the spool file does not parse) or `unreadable` (the file
     could not be read within `UnreadableRetryLimit`), so an operator can tell a defective record
     from a disk fault without opening `dead-letter/`. Second, the answer for a record that names
     a key the receiver does not know is stated: the status code is the whole contract, and the
     worker reads nothing else from the response. `503` while the keys are not loaded yet, so the
     record is retried; `422` when the key is gone for good, so it is dead-lettered. `404`, `401`
     and `400` are the wrong answers: the first two retry a record that can never be decrypted,
     the last dead-letters one that a key loaded a minute later could have stored. Reading a
     problem+json body to decide was considered and left out.
   - > **Amended (2026-10-12, issue #71):** the body still decides nothing, but it now informs. For
     a single record rejected permanently while an `IAuditRejectionObserver` is registered, the
     worker reads the top-level `code` of an `application/problem+json` body and, after the record
     is dead-lettered, tells each observer the status and code, so a consumer can refresh its
     sealing key on `422 sealing.unknown_key`. See ADR 0030.
   - > **Amended (2026-09-30, issue #33):** `DrainWorker` is the only retrying layer on the
     delivery path. The delivery client calls `RemoveAllResilienceHandlers()`, so a resilience
     handler inherited from the consumer's `ConfigureHttpClientDefaults` (the Aspire
     `AddStandardResilienceHandler()` pattern) no longer retries the POST, replaces
     `DeliveryTimeout` with its own attempt timeout, or logs at Error. A consumer handler added to
     the delivery client after `AddEncryptedSpoolAuditSink` stays in the pipeline; one added
     before it is removed too.

8. **Deletion of spool files by a compromised host is an accepted risk.** Encryption does nothing
   against it. The mitigation is to shorten the window: a short `DrainInterval`, so records sit on
   disk for seconds rather than minutes, and monitoring on app2 for a producer that has gone quiet.

## Consequences

- Audit writes cost one fsync each — single-digit to tens of milliseconds on ordinary SSDs, more on
  network storage. Audit volume is small relative to ordinary traffic (mutating operations, not
  every request), but the cost lands on the business path and must be documented and measured,
  because nobody will guess that audit is the source of the latency.
- Dropping at 100 % is deliberate, bounded, loud, visible loss. A ring buffer was never an option:
  it would let an attacker push out the record of their own action by generating noise.
- **`Dropped` is returned for exactly one condition in this sink: the spool is at 100 % of cap.**
  *Amended (2026-10-07, issue #69):* "at cap" now means the tracker's tally is at cap. The tally
  can err high — failed writes counted as landed, releases that overlap a measure ignored,
  deletions made behind the process's back — so a record can be dropped for room that freed up
  less than one `SpoolFullRecheckInterval` ago. That is the bounded risk #69 accepted in return
  for a refused write costing no directory scan; the tally never errs low, and `Dropped` still
  answers no other condition. That fence matters more than it looks. `Dropped` is the one thing a sink can say that makes the
  companion log disappear and the success counter stay flat — which is precisely why it must never
  become the convenient answer to an awkward failure. Every other failure here — spool write,
  serialization, encryption, a key that cannot be obtained — still throws and propagates under
  ADR 0016 D2. The exception-propagation guarantee itself has no exceptions.
- One malformed record can no longer take down auditing for the whole application, because the
  queue moves past it — but it does take the instance out of rotation until someone clears
  `dead-letter/` by hand. That is the intended trade: a record that never reached the audit store
  must not be something an operator can fail to notice.
- `dead-letter/` is deliberately not self-cleaning. It is evidence.
- *Amended (2026-12-03, group commit):* which records of a group were delivered is kept in memory
  only. After a restart a partly delivered group is delivered again whole, and a record of it that
  was dead-lettered may be dead-lettered a second time, under a new name. Delivery was
  at-least-once already and the receiver deduplicates on `eventId`. A crash can also leave a
  failed group's `.tmp` for the next start-up to promote, as a failed single write could before.

## Rejected alternatives

- **fsync configurable, or off by default.** Turning it off silently voids the guarantee that
  write-ahead exists for, and nothing in review would show it.
- **Group commit** across a few-millisecond window. Keeps the guarantee and cuts fsync count under
  load, but is markedly harder to write and to test, and solves a problem nobody had measured.
  - > **Amended (2026-10-07, issue #69):** still rejected, now with a measurement. Issue #69
    measured the cost that gate imposed: eight concurrent writers queued behind one fsync. The
    fix here removes the queue (writers overlap in their own fsyncs) and leaves the one-fsync-per-
    record rule alone. Sharing one fsync across a window of records (segment files, a changed
    spool format) is deferred as #69 part 3b, to be taken up only if overlapping fsyncs prove not
    to be enough.
  - > **Amended (2026-12-03):** adopted, see D1. Overlapping fsyncs were not enough: on btrfs
    each one writes about 80 KB of filesystem metadata, and with a busy disk a host's PAT verify
    p99 rose to between 36 and 625 ms where the same host on tmpfs measured 2 to 4 ms. There is
    no time window: a group is what queued during the previous fsync, so a lone writer never
    waits for company. A write-ahead journal (one appended file, fsynced per group) was also
    considered; it would change every record's on-disk form and the drain's settle logic, where
    group files leave a lone record's `.env` as it was.
- **Retrying a permanently rejected record forever.** What issue #22 originally described. The
  drain runs oldest-first, so one bad record blocks the queue, the spool fills, and at 100 % the
  package starts rejecting new events — a single corrupt record disables auditing everywhere.
- **Dead-lettering after N attempts regardless of status code.** Simpler and independent of which
  codes app2 actually returns, but a long app2 outage would dead-letter records that were perfectly
  deliverable.
- **Skipping a bad record and retrying it later.** Nothing is ever set aside, but the spool slowly
  fills with undeliverable records until it hits the cap.
- **Throwing when the spool is full.** Strictly consistent with ADR 0016 D2 and with every other
  failure path here, and it guarantees no operation ever completes unaudited — but it converts a
  sustained app2 outage into a total application outage.
  - > **Amended (2026-12-15, ADR 0046):** no longer rejected: throwing is the default, from core rather than from
    the sink, and `FullSpoolBehavior = Drop` keeps the choice made here.
- **Falling back to `ToString()` for values that will not serialize.** The business operation would
  never fail because of audit, at the price of an audit record that has quietly lost its structure
  — and someone will rely on that record during an investigation.
