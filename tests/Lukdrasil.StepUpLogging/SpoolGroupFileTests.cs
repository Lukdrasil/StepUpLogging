using System.Net;
using Lukdrasil.StepUpLogging.Audit.EncryptedSpool;
using Microsoft.Extensions.Time.Testing;

namespace Lukdrasil.StepUpLogging.Tests;

/// <summary>
/// A group file in the <see cref="Spool"/> (ADR 0020 D3, amended): each record in it is counted,
/// delivered and set aside on its own, and the file goes once its last record has.
/// </summary>
public class SpoolGroupFileTests
{
    private static readonly DateTimeOffset Noon = new(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);

    private static EncryptedSpoolOptions OptionsFor(TempSpoolDirectory root) => new()
    {
        // A spool below the temporary root, so its dead-letter sibling is thrown away with it.
        SpoolDirectory = Path.Combine(root.FullPath, "spool"),
        SpoolMaxEntries = 100
    };

    private static SpoolEnvelope[] ThreeEnvelopes() =>
        [.. Enumerable.Range(0, 3).Select(i => SpoolEnvelopes.CreatedAt(Noon.AddMilliseconds(i)))];

    private static async Task<(Spool Spool, string GroupPath)> SpoolHoldingGroupAsync(EncryptedSpoolOptions options, SpoolEnvelope[] envelopes)
    {
        Directory.CreateDirectory(options.SpoolDirectory);
        var groupPath = await SpoolGroupCommitTests.WriteGroupAsync(options.SpoolDirectory, envelopes);
        return (new Spool(options, new FakeTimeProvider()), groupPath);
    }

    [Fact]
    public async Task Measure_GroupFile_CountsEveryRecordInIt()
    {
        using var root = new TempSpoolDirectory();
        var envelopes = ThreeEnvelopes();
        var (spool, groupPath) = await SpoolHoldingGroupAsync(OptionsFor(root), envelopes);

        var usage = spool.Measure();

        Assert.Equal(3, usage.Records);
        Assert.Equal(new FileInfo(groupPath).Length, usage.Bytes);
        Assert.Equal(envelopes.Sum(envelope => (long)envelope.ToUtf8Bytes().Length), usage.Bytes);
    }

    [Fact]
    public async Task Reserve_RecordsCommittedAsOneGroup_TallyMatchesTheDisk()
    {
        using var root = new TempSpoolDirectory();
        var options = OptionsFor(root);
        var fsyncs = new DurableWrites();
        var spool = new Spool(options, new FakeTimeProvider(), new SpoolWriter(options.SpoolDirectory, fsyncs.WriteAsync));
        var first = fsyncs.Hold(1);

        var firstWrite = spool.Reserve(SpoolEnvelopes.CreatedAt(Noon)).WriteAsync();
        await first.Entered;
        var grouped = ThreeEnvelopes().Select(envelope => spool.Reserve(envelope).WriteAsync()).ToArray();
        first.Release();
        await Task.WhenAll([firstWrite, .. grouped]);

        Assert.Equal(2, fsyncs.Count);
        Assert.Equal(4, spool.Usage.Records);
        Assert.Equal(spool.Measure(), spool.Usage);
    }

    [Fact]
    public async Task Remove_EveryRecordOfAGroup_DeletesTheFileWithTheLastAndFreesItsRoom()
    {
        using var root = new TempSpoolDirectory();
        var (spool, groupPath) = await SpoolHoldingGroupAsync(OptionsFor(root), ThreeEnvelopes());
        var entries = spool.ReadOldestFirst().ToArray();

        spool.Remove(entries[0]);
        spool.Remove(entries[1]);

        Assert.True(File.Exists(groupPath));
        Assert.Equal(3, spool.Usage.Records);

        spool.Remove(entries[2]);

        Assert.False(File.Exists(groupPath));
        Assert.Equal(0, spool.Usage.Records);
        Assert.Equal(0, spool.Usage.Bytes);
    }

    [Fact]
    public async Task ReadOldestFirst_AfterSomeRecordsOfAGroupWereRemoved_YieldsOnlyTheRest()
    {
        using var root = new TempSpoolDirectory();
        var envelopes = ThreeEnvelopes();
        var (spool, _) = await SpoolHoldingGroupAsync(OptionsFor(root), envelopes);
        spool.Remove(spool.ReadOldestFirst().First());

        var reread = spool.ReadOldestFirst().Select(entry => entry.Envelope!.EventId).ToArray();

        Assert.Equal(envelopes[1..].Select(envelope => envelope.EventId), reread);
    }

    [Fact]
    public async Task SetAside_RecordOfAGroup_KeepsItsBytesAloneInDeadLetterAndTheRestInTheGroup()
    {
        using var root = new TempSpoolDirectory();
        var options = OptionsFor(root);
        var envelopes = ThreeEnvelopes();
        var (spool, groupPath) = await SpoolHoldingGroupAsync(options, envelopes);
        var entries = spool.ReadOldestFirst().ToArray();

        var deadLetterPath = spool.SetAside(entries[1]);

        Assert.Equal(Path.Combine(spool.DeadLetterDirectory, SpoolFile.NameFor(envelopes[1])), deadLetterPath);
        Assert.Equal(envelopes[1].ToUtf8Bytes(), File.ReadAllBytes(deadLetterPath));
        Assert.True(File.Exists(groupPath));
        Assert.Equal(
            [envelopes[0].EventId, envelopes[2].EventId],
            spool.ReadOldestFirst().Select(entry => entry.Envelope!.EventId));

        spool.Remove(entries[0]);
        spool.Remove(entries[2]);

        Assert.False(File.Exists(groupPath));
        Assert.Equal(0, spool.Usage.Records);
    }

    [Fact]
    public async Task SetAside_CorruptGroupFile_MovesItWholeAndFreesEveryRecordInIt()
    {
        using var root = new TempSpoolDirectory();
        var options = OptionsFor(root);
        var (spool, groupPath) = await SpoolHoldingGroupAsync(options, ThreeEnvelopes());
        File.WriteAllText(groupPath, "{ not an envelope");
        _ = spool.Usage;

        var entry = Assert.Single(spool.ReadOldestFirst());
        var deadLetterPath = spool.SetAside(entry);

        Assert.True(entry.IsCorrupt);
        Assert.Equal(Path.Combine(spool.DeadLetterDirectory, Path.GetFileName(groupPath)), deadLetterPath);
        Assert.Equal(0, spool.Usage.Records);
        Assert.Equal(0, spool.Usage.Bytes);
    }

    [Fact]
    public async Task DrainAsync_GroupFile_PostsEachRecordsOwnBytesAndDeletesTheFile()
    {
        using var harness = new SpoolDrainHarness(FakeAuditReceiver.Responding(HttpStatusCode.OK));
        var envelopes = ThreeEnvelopes();
        Directory.CreateDirectory(harness.SpoolOptions.SpoolDirectory);
        await SpoolGroupCommitTests.WriteGroupAsync(harness.SpoolOptions.SpoolDirectory, envelopes);

        await harness.Worker.DrainAsync(TestContext.Current.CancellationToken);

        Assert.Equal(envelopes.Select(envelope => envelope.ToUtf8Bytes()), harness.Receiver.Requests.Select(request => request.Body));
        Assert.All(harness.Receiver.Requests, request => Assert.Equal(harness.AuditEndpoint, request.Uri));
        Assert.Empty(harness.SpooledFileNames());
        Assert.Equal(0, harness.Spool.Usage.Records);
    }

    [Fact]
    public async Task DrainAsync_GroupFileOneRecordRejected_DeadLettersThatRecordAloneAndDeliversTheRest()
    {
        using var harness = new SpoolDrainHarness(
            FakeAuditReceiver.Responding(HttpStatusCode.OK, HttpStatusCode.UnprocessableEntity, HttpStatusCode.OK));
        var envelopes = ThreeEnvelopes();
        Directory.CreateDirectory(harness.SpoolOptions.SpoolDirectory);
        await SpoolGroupCommitTests.WriteGroupAsync(harness.SpoolOptions.SpoolDirectory, envelopes);

        await harness.Worker.DrainAsync(TestContext.Current.CancellationToken);

        Assert.Equal(3, harness.Receiver.Requests.Count);
        Assert.Empty(harness.SpooledFileNames());
        Assert.Equal([SpoolFile.NameFor(envelopes[1])], harness.DeadLetteredFileNames());
    }
}
