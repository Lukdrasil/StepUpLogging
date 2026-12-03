using Lukdrasil.StepUpLogging.Audit.EncryptedSpool;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Lukdrasil.StepUpLogging.Tests;

/// <summary>
/// Behaviour of <see cref="EncryptedSpoolAuditSink"/> under concurrent writers (issue #69, ADR 0020
/// D1 as amended): writes that arrive during an fsync share the next one instead of queueing for one
/// each, and a full spool reports its losses at Critical without one log line per dropped record.
/// </summary>
public class EncryptedSpoolConcurrentWriteTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private static EncryptedSpoolOptions OptionsFor(TempSpoolDirectory spool, int maxEntries = 100) => new()
    {
        SpoolDirectory = spool.FullPath,
        ModuleName = "orders-api",
        Version = "4.0.0",
        SpoolMaxEntries = maxEntries
    };

    private static EncryptedSpoolAuditSink CreateSink(
        EncryptedSpoolOptions options,
        SpoolWriter writer,
        ILogger<EncryptedSpoolAuditSink>? logger = null)
    {
        var time = new FakeTimeProvider();
        return new(
            Options.Create(options),
            new Spool(options, time, writer),
            new FakeAuditPayloadEncryptor(),
            time,
            logger ?? NullLogger<EncryptedSpoolAuditSink>.Instance);
    }

    private static AuditEvent SpoolableEvent() =>
        AuditEvent.Success("order.cancel", "user-42", "user") with
        {
            EventId = Guid.CreateVersion7(),
            TimestampUtc = DateTimeOffset.UtcNow
        };

    private static async Task<bool> FinishesWithinPatience(Task task) =>
        await Task.WhenAny(task, Task.Delay(Patience, TestContext.Current.CancellationToken)) == task;

    [Fact]
    public async Task WriteAsync_WritesArrivingWhileAnFsyncIsInFlight_AreStoredTogetherByTheNextFsync()
    {
        using var spool = new TempSpoolDirectory();
        var fsyncs = new DurableWrites();
        var first = fsyncs.Hold(1);
        using var sink = CreateSink(OptionsFor(spool), new SpoolWriter(spool.FullPath, fsyncs.WriteAsync));

        var firstWrite = sink.WriteAsync(SpoolableEvent()).AsTask();
        Assert.True(await FinishesWithinPatience(first.Entered), "the first write never reached the durable-write seam");
        var waiting = Enumerable.Range(0, 8).Select(_ => sink.WriteAsync(SpoolableEvent()).AsTask()).ToArray();
        first.Release();

        // The fsync dominates a write: the eight that arrived during one share the next one rather
        // than paying for eight (group commit, ADR 0020 D1 as amended), and each is Stored only after it.
        Assert.True(await FinishesWithinPatience(Task.WhenAll([firstWrite, .. waiting])));
        Assert.All(await Task.WhenAll([firstWrite, .. waiting]), result => Assert.Equal(AuditWriteResult.Stored, result));
        Assert.Equal(2, fsyncs.Count);
        Assert.Equal(9, new SpoolReader(spool.FullPath).ReadOldestFirst().Count());
    }

    [Fact]
    public async Task WriteAsync_FiftyDropsAtTheCapWithinOneRecheckInterval_LogOneCritical()
    {
        using var spool = new TempSpoolDirectory();
        var logger = new RecordingLogger<EncryptedSpoolAuditSink>();
        using var sink = CreateSink(OptionsFor(spool, maxEntries: 1), new SpoolWriter(spool.FullPath), logger);
        Assert.Equal(AuditWriteResult.Stored, await sink.WriteAsync(SpoolableEvent()));

        var results = new List<AuditWriteResult>();
        for (var i = 0; i < 50; i++)
        {
            results.Add(await sink.WriteAsync(SpoolableEvent()));
        }

        Assert.All(results, result => Assert.Equal(AuditWriteResult.Dropped, result));
        Assert.Single(logger.MessagesAt(LogLevel.Critical));
    }
}
