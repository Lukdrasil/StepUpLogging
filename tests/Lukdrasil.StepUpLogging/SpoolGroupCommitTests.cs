using Lukdrasil.StepUpLogging.Audit.EncryptedSpool;

namespace Lukdrasil.StepUpLogging.Tests;

/// <summary>
/// Group commit in <see cref="SpoolWriter"/> (ADR 0020 D1, amended): one fsync is in flight at a
/// time, the records that arrive while it runs share the next one, and no caller returns before the
/// fsync that covers its own record.
/// </summary>
public class SpoolGroupCommitTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    private static readonly DateTimeOffset Noon = new(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);

    private static SpoolEnvelope EnvelopeNumber(int i) => SpoolEnvelopes.CreatedAt(Noon.AddMilliseconds(i));

    private static async Task<bool> FinishesWithinPatience(Task task) =>
        await Task.WhenAny(task, Task.Delay(Patience, TestContext.Current.CancellationToken)) == task;

    private static async Task<bool> StaysPending(Task task) =>
        await Task.WhenAny(task, Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken)) != task;

    private static string[] SpooledFiles(TempSpoolDirectory spool) =>
        [.. Directory.EnumerateFiles(spool.FullPath).Select(Path.GetFileName).Order()!];

    [Fact]
    public async Task WriteAsync_LoneRecord_IsCommittedAtOnceAsItsOwnEnvelopeFileWithOneFsync()
    {
        using var spool = new TempSpoolDirectory();
        var fsyncs = new DurableWrites();
        var envelope = EnvelopeNumber(0);

        await new SpoolWriter(spool.FullPath, fsyncs.WriteAsync).WriteAsync(envelope);

        Assert.Equal(1, fsyncs.Count);
        Assert.Equal([SpoolFile.NameFor(envelope)], SpooledFiles(spool));
        Assert.Equal(envelope.ToUtf8Bytes(), File.ReadAllBytes(Path.Combine(spool.FullPath, SpoolFile.NameFor(envelope))));
    }

    [Fact]
    public async Task WriteAsync_TenRecordsArriveWhileAnFsyncIsInFlight_AllTenShareTheNextFsync()
    {
        using var spool = new TempSpoolDirectory();
        var fsyncs = new DurableWrites();
        var writer = new SpoolWriter(spool.FullPath, fsyncs.WriteAsync);
        var first = fsyncs.Hold(1);
        var envelopes = Enumerable.Range(0, 11).Select(EnvelopeNumber).ToArray();

        var firstWrite = writer.WriteAsync(envelopes[0]);
        Assert.True(await FinishesWithinPatience(first.Entered), "the first write never reached its fsync");
        var waiting = envelopes[1..].Select(writer.WriteAsync).ToArray();

        Assert.True(await StaysPending(Task.WhenAny(waiting)), "a record returned before any fsync covered it");
        first.Release();
        Assert.True(await FinishesWithinPatience(Task.WhenAll([firstWrite, .. waiting])));

        Assert.Equal(2, fsyncs.Count);
        var group = Assert.Single(SpooledFiles(spool), name => name.EndsWith(SpoolFile.GroupExtension, StringComparison.Ordinal));
        Assert.Equal(10, SpoolFile.RecordCountOf(group));
        Assert.Equal(
            envelopes.Select(envelope => envelope.EventId).Order(),
            new SpoolReader(spool.FullPath).ReadOldestFirst().Select(entry => entry.Envelope!.EventId).Order());
    }

    [Fact]
    public async Task WriteAsync_GroupHeldInItsFsync_NoCallerInTheGroupReturnsUntilThatFsyncDoes()
    {
        using var spool = new TempSpoolDirectory();
        var fsyncs = new DurableWrites();
        var writer = new SpoolWriter(spool.FullPath, fsyncs.WriteAsync);
        var first = fsyncs.Hold(1);
        var second = fsyncs.Hold(2);

        var firstWrite = writer.WriteAsync(EnvelopeNumber(0));
        Assert.True(await FinishesWithinPatience(first.Entered));
        var grouped = Enumerable.Range(1, 3).Select(i => writer.WriteAsync(EnvelopeNumber(i))).ToArray();
        first.Release();

        Assert.True(await FinishesWithinPatience(second.Entered), "the waiting records were not committed after the first fsync");
        Assert.True(await FinishesWithinPatience(firstWrite));
        Assert.All(grouped, write => Assert.False(write.IsCompleted));
        Assert.True(await StaysPending(Task.WhenAny(grouped)));

        second.Release();
        Assert.True(await FinishesWithinPatience(Task.WhenAll(grouped)));
    }

    [Fact]
    public async Task WriteAsync_GroupFsyncFails_EveryCallerInTheGroupFailsAndTheNextRecordIsCommitted()
    {
        using var spool = new TempSpoolDirectory();
        var fsyncs = new DurableWrites();
        var writer = new SpoolWriter(spool.FullPath, fsyncs.WriteAsync);
        var first = fsyncs.Hold(1);
        fsyncs.Fail(2, new IOException("fsync failed"));
        var lead = EnvelopeNumber(0);

        var firstWrite = writer.WriteAsync(lead);
        Assert.True(await FinishesWithinPatience(first.Entered));
        var grouped = Enumerable.Range(1, 3).Select(i => writer.WriteAsync(EnvelopeNumber(i))).ToArray();
        first.Release();

        await firstWrite;
        foreach (var write in grouped)
        {
            var failure = await Assert.ThrowsAsync<IOException>(() => write);
            Assert.Equal("fsync failed", failure.Message);
        }

        var next = EnvelopeNumber(4);
        Assert.True(await FinishesWithinPatience(writer.WriteAsync(next)), "a failed group left the writer unable to commit");
        Assert.Equal(3, fsyncs.Count);
        Assert.Equal([SpoolFile.NameFor(lead), SpoolFile.NameFor(next)], SpooledFiles(spool).Where(name => !name.EndsWith(SpoolFile.TemporaryExtension, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task WriteAsync_CallerStopsWaiting_ItsRecordIsStillCommitted()
    {
        using var spool = new TempSpoolDirectory();
        var fsyncs = new DurableWrites();
        var writer = new SpoolWriter(spool.FullPath, fsyncs.WriteAsync);
        var first = fsyncs.Hold(1);
        var envelope = EnvelopeNumber(1);

        var firstWrite = writer.WriteAsync(EnvelopeNumber(0));
        Assert.True(await FinishesWithinPatience(first.Entered));
        var write = writer.WriteAsync(envelope);
        using var giveUp = new CancellationTokenSource();
        var waited = write.WaitAsync(giveUp.Token);
        await giveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waited);
        first.Release();

        // There is no token to cancel a write with (ADR 0016 D6): a caller that stops waiting
        // leaves its record to be committed with the next group, never withdrawn.
        Assert.True(await FinishesWithinPatience(Task.WhenAll(firstWrite, write)));
        Assert.Contains(SpoolFile.NameFor(envelope), SpooledFiles(spool));
    }

    [Fact]
    public async Task WriteAsync_SixtyFourConcurrentWriters_EveryRecordLandsWithFewerFsyncsThanRecords()
    {
        using var spool = new TempSpoolDirectory();
        var fsyncs = new DurableWrites(fsyncTime: TimeSpan.FromMilliseconds(5));
        var writer = new SpoolWriter(spool.FullPath, fsyncs.WriteAsync);

        await Task.WhenAll(Enumerable.Range(0, 64).Select(i => Task.Run(() => writer.WriteAsync(EnvelopeNumber(i)), TestContext.Current.CancellationToken)));

        Assert.InRange(fsyncs.Count, 1, 63);
        Assert.Empty(Directory.GetFiles(spool.FullPath, $"*{SpoolFile.TemporaryExtension}"));
        Assert.Equal(64, new SpoolReader(spool.FullPath).ReadOldestFirst().Select(entry => entry.Envelope!.EventId).Distinct().Count());
    }

    [Fact]
    public async Task WriteAsync_MoreRecordsWaitingThanOneGroupHolds_SplitsThemAcrossFsyncs()
    {
        using var spool = new TempSpoolDirectory();
        var fsyncs = new DurableWrites();
        var writer = new SpoolWriter(spool.FullPath, fsyncs.WriteAsync);
        var first = fsyncs.Hold(1);
        var waitingCount = SpoolWriter.MaxGroupRecords + 10;

        var firstWrite = writer.WriteAsync(EnvelopeNumber(0));
        Assert.True(await FinishesWithinPatience(first.Entered));
        var waiting = Enumerable.Range(1, waitingCount).Select(i => writer.WriteAsync(EnvelopeNumber(i))).ToArray();
        first.Release();
        await Task.WhenAll([firstWrite, .. waiting]);

        Assert.Equal(3, fsyncs.Count);
        Assert.Equal(
            [10, SpoolWriter.MaxGroupRecords],
            SpooledFiles(spool).Where(name => name.EndsWith(SpoolFile.GroupExtension, StringComparison.Ordinal)).Select(SpoolFile.RecordCountOf).Order());
    }

    [Fact]
    public async Task ReadOldestFirst_GroupFile_YieldsEachRecordWithTheBytesItsOwnFileWouldHold()
    {
        using var spool = new TempSpoolDirectory();
        var envelopes = Enumerable.Range(0, 3).Select(EnvelopeNumber).ToArray();
        var groupPath = await WriteGroupAsync(spool.FullPath, envelopes);

        var entries = new SpoolReader(spool.FullPath).ReadOldestFirst().ToArray();

        Assert.Equal(3, entries.Length);
        for (var i = 0; i < envelopes.Length; i++)
        {
            Assert.Equal(envelopes[i].EventId, entries[i].Envelope!.EventId);
            Assert.Equal(envelopes[i].ToUtf8Bytes(), entries[i].Contents);
            Assert.Equal(Path.Combine(spool.FullPath, SpoolFile.NameFor(envelopes[i])), entries[i].FilePath);
            Assert.Equal(groupPath, entries[i].GroupPath);
        }
    }

    [Fact]
    public async Task ReadOldestFirst_GroupFileOfAnotherCountThanItsName_IsOneCorruptEntryForTheWholeFile()
    {
        using var spool = new TempSpoolDirectory();
        var groupPath = await WriteGroupAsync(spool.FullPath, [EnvelopeNumber(0), EnvelopeNumber(1)]);
        var misnamed = Path.Combine(spool.FullPath, SpoolFile.GroupNameFor(SpoolFile.NameFor(EnvelopeNumber(0)), 3));
        File.Move(groupPath, misnamed);

        var entry = Assert.Single(new SpoolReader(spool.FullPath).ReadOldestFirst());

        Assert.True(entry.IsCorrupt);
        Assert.Equal(misnamed, entry.FilePath);
        Assert.Null(entry.GroupPath);
    }

    [Fact]
    public async Task Restart_CompleteGroupLeftInItsTemporaryFile_PromotesItToItsGroupName()
    {
        using var spool = new TempSpoolDirectory();
        var envelopes = Enumerable.Range(0, 3).Select(EnvelopeNumber).ToArray();
        var groupPath = await WriteGroupAsync(spool.FullPath, envelopes);
        File.Move(groupPath, Path.Combine(spool.FullPath, "20260813T1200000000000Z-crashed.tmp"));

        _ = new SpoolWriter(spool.FullPath);

        Assert.Equal([Path.GetFileName(groupPath)], SpooledFiles(spool));
        Assert.Equal(envelopes.Select(envelope => envelope.EventId), new SpoolReader(spool.FullPath).ReadOldestFirst().Select(entry => entry.Envelope!.EventId));
    }

    [Fact]
    public async Task Restart_GroupTruncatedInItsTemporaryFile_DeletesIt()
    {
        using var spool = new TempSpoolDirectory();
        var groupPath = await WriteGroupAsync(spool.FullPath, [EnvelopeNumber(0), EnvelopeNumber(1)]);
        var bytes = File.ReadAllBytes(groupPath);
        File.Delete(groupPath);
        File.WriteAllBytes(Path.Combine(spool.FullPath, "20260813T1200000000000Z-crashed.tmp"), bytes[..^10]);

        _ = new SpoolWriter(spool.FullPath);

        Assert.Empty(SpooledFiles(spool));
    }

    /// <summary>Writes <paramref name="envelopes"/> as one group, the way concurrent writers leave them, and returns its path.</summary>
    internal static async Task<string> WriteGroupAsync(string spoolDirectory, SpoolEnvelope[] envelopes)
    {
        var fsyncs = new DurableWrites();
        var writer = new SpoolWriter(spoolDirectory, fsyncs.WriteAsync);
        var first = fsyncs.Hold(1);
        var leader = SpoolEnvelopes.CreatedAt(Noon.AddDays(-1));

        var leaderWrite = writer.WriteAsync(leader);
        await first.Entered;
        var grouped = envelopes.Select(writer.WriteAsync).ToArray();
        first.Release();
        await Task.WhenAll([leaderWrite, .. grouped]);

        File.Delete(Path.Combine(spoolDirectory, SpoolFile.NameFor(leader)));
        return Path.Combine(spoolDirectory, SpoolFile.GroupNameFor(SpoolFile.NameFor(envelopes[0]), envelopes.Length));
    }
}

/// <summary>
/// The durable write of <see cref="SpoolWriter"/>, faked: each call is one fsync, counted, and a
/// test can hold a given call until it releases it, or make it fail.
/// </summary>
internal sealed class DurableWrites(TimeSpan fsyncTime = default)
{
    private readonly Dictionary<int, HeldFsync> _held = [];
    private readonly Dictionary<int, Exception> _failures = [];
    private int _count;

    /// <summary>How many durable writes, each one fsync, were started.</summary>
    public int Count => Volatile.Read(ref _count);

    /// <summary>Holds the <paramref name="call"/>th durable write (counting from 1) until its <see cref="HeldFsync.Release"/>.</summary>
    public HeldFsync Hold(int call)
    {
        var held = new HeldFsync();
        lock (_held)
        {
            _held[call] = held;
        }

        return held;
    }

    /// <summary>Makes the <paramref name="call"/>th durable write throw <paramref name="failure"/> without writing.</summary>
    public void Fail(int call, Exception failure)
    {
        lock (_held)
        {
            _failures[call] = failure;
        }
    }

    public async Task WriteAsync(string path, byte[] contents)
    {
        var call = Interlocked.Increment(ref _count);
        HeldFsync? held;
        Exception? failure;
        lock (_held)
        {
            held = _held.GetValueOrDefault(call);
            failure = _failures.GetValueOrDefault(call);
        }

        if (held is not null)
        {
            held.Enter();
            await held.Released;
        }

        if (failure is not null)
        {
            throw failure;
        }

        if (fsyncTime > TimeSpan.Zero)
        {
            await Task.Delay(fsyncTime);
        }

        await File.WriteAllBytesAsync(path, contents);
    }
}

/// <summary>One durable write held mid-flight.</summary>
internal sealed class HeldFsync
{
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once the write reached its fsync.</summary>
    public Task Entered => _entered.Task;

    internal Task Released => _released.Task;

    internal void Enter() => _entered.TrySetResult();

    /// <summary>Lets the write finish.</summary>
    public void Release() => _released.TrySetResult();
}
