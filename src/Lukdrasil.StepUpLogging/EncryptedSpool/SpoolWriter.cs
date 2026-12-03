using System.Text.Json;

namespace Lukdrasil.StepUpLogging.Audit.EncryptedSpool;

/// <summary>One spool record ready to write: the file name it is stored under and its exact bytes.</summary>
internal readonly record struct SpoolRecord(string FileName, byte[] Contents);

/// <summary>
/// Writes <see cref="SpoolEnvelope"/>s into the spool directory with group commit: one durable write
/// is in flight at a time, and the records that arrive while it runs are written together by the
/// next one, so concurrent writers share an fsync instead of paying one each (ADR 0020 D1 as
/// amended). A record written alone goes to a file of its own, as it always has; records committed
/// together go to one group file, their envelopes concatenated. Either is written to a <c>.tmp</c>
/// file, flushed to the device, then atomically renamed into place, so a reader only ever sees
/// complete files and a crash mid-write cannot leave a truncated one (ADR 0020 D1-D3).
/// </summary>
/// <remarks>
/// Thread-safe. No caller returns before the fsync that covers its own record; a failed write fails
/// every caller in its group, and the group after it is written as usual. There is no background
/// loop to start or stop: the writer whose record finds no write in flight commits it, and hands the
/// records that queued meanwhile to the thread pool, which commits until none is left.
/// </remarks>
internal sealed class SpoolWriter
{
    /// <summary>The most records one fsync carries, so one group file stays a few hundred kilobytes.</summary>
    internal const int MaxGroupRecords = 256;

    private readonly string _spoolDirectory;
    private readonly Func<string, byte[], Task> _writeDurably;
    private readonly Lock _queueGate = new();
    private List<PendingRecord> _queue = [];
    private bool _committing;

    /// <summary>
    /// Prepares the spool directory and recovers any <c>.tmp</c> file left behind by a crash. Its
    /// bytes were already fsynced before the crash (<see cref="WriteAsync(SpoolEnvelope)"/>), so a <c>.tmp</c>
    /// that still parses as whole envelopes holds records that may have been acknowledged to their
    /// callers — only the rename into place did not survive — and is promoted to its <c>.env</c>
    /// name, or its <c>.grp</c> name when it holds a group, rather than discarded. Only a <c>.tmp</c>
    /// that fails to parse, i.e. one truncated mid-write, is deleted.
    /// </summary>
    public SpoolWriter(string spoolDirectory)
        : this(spoolDirectory, WriteDurablyAsync)
    {
    }

    /// <summary>
    /// As the public constructor, with the durable write replaced — the seam a test uses to count
    /// fsyncs, hold one mid-flight, or make one fail. Each call is one fsync.
    /// </summary>
    internal SpoolWriter(string spoolDirectory, Func<string, byte[], Task> writeDurably)
    {
        _spoolDirectory = spoolDirectory;
        _writeDurably = writeDurably;
        Directory.CreateDirectory(spoolDirectory);
        RecoverOrphanedTemporaryFiles();
    }

    /// <summary>
    /// Serializes <paramref name="envelope"/> into the bytes and file name it is spooled under, so
    /// the caller knows what the record will cost before it reserves room for it.
    /// </summary>
    internal static SpoolRecord Prepare(SpoolEnvelope envelope) =>
        new(SpoolFile.NameFor(envelope), envelope.ToUtf8Bytes());

    /// <summary>Writes <paramref name="record"/> and returns only once it is durably on disk and in place.</summary>
    public Task WriteAsync(SpoolRecord record)
    {
        var pending = new PendingRecord(record);
        bool leads;
        lock (_queueGate)
        {
            _queue.Add(pending);
            leads = !_committing;
            _committing = true;
        }

        if (leads)
        {
            _ = LeadAsync();
        }

        return pending.Written;
    }

    // The record that found no write in flight is committed on its caller's own path, with no hop and
    // no wait for company: a lone writer costs what it did before group commit. What queued behind it
    // is committed off that path, so no caller waits for a group after its own.
    private async Task LeadAsync()
    {
        await CommitAsync(TakeGroupOrStop()!).ConfigureAwait(false);
        if (HasQueuedOrStop())
        {
            _ = Task.Run(CommitUntilIdleAsync);
        }
    }

    private async Task CommitUntilIdleAsync()
    {
        while (TakeGroupOrStop() is { } group)
        {
            await CommitAsync(group).ConfigureAwait(false);
        }
    }

    private List<PendingRecord>? TakeGroupOrStop()
    {
        lock (_queueGate)
        {
            if (_queue.Count == 0)
            {
                _committing = false;
                return null;
            }

            if (_queue.Count <= MaxGroupRecords)
            {
                var all = _queue;
                _queue = [];
                return all;
            }

            var group = _queue[..MaxGroupRecords];
            _queue.RemoveRange(0, MaxGroupRecords);
            return group;
        }
    }

    private bool HasQueuedOrStop()
    {
        lock (_queueGate)
        {
            _committing = _queue.Count > 0;
            return _committing;
        }
    }

    // Never throws: every caller in the group learns the outcome from its own task, and the writer
    // stays able to commit the next group.
    private async Task CommitAsync(List<PendingRecord> group)
    {
        try
        {
            await WriteGroupAsync(group).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            foreach (var pending in group)
            {
                pending.Fail(ex);
            }

            return;
        }

        foreach (var pending in group)
        {
            pending.Succeed();
        }
    }

    private async Task WriteGroupAsync(List<PendingRecord> group)
    {
        var (fileName, contents) = group is [var only]
            ? (only.Record.FileName, only.Record.Contents)
            : (SpoolFile.GroupNameFor(group[0].Record.FileName, group.Count), Concatenate(group));
        var finalPath = Path.Combine(_spoolDirectory, fileName);
        var temporaryPath = Path.ChangeExtension(finalPath, SpoolFile.TemporaryExtension);

        await _writeDurably(temporaryPath, contents).ConfigureAwait(false);

        // The rename is atomic on one volume, so a reader sees the file whole or not at all. The
        // directory entry itself is not fsynced — .NET has no portable API for that — so a power
        // loss right here can cost the rename, never the records' bytes (ADR 0020 D1): the next
        // start-up's recovery sweep re-attempts exactly this rename for a `.tmp` that survived.
        File.Move(temporaryPath, finalPath);
    }

    // No separator: a group file is exactly the bytes of its records' own files, so the tally the
    // cap is judged on stays exact, and each record is read back with the bytes it was spooled with.
    private static byte[] Concatenate(List<PendingRecord> group)
    {
        var contents = new byte[group.Sum(pending => pending.Record.Contents.Length)];
        var offset = 0;
        foreach (var pending in group)
        {
            pending.Record.Contents.CopyTo(contents, offset);
            offset += pending.Record.Contents.Length;
        }

        return contents;
    }

    /// <summary>
    /// Writes <paramref name="envelope"/> and returns only once it is durably on disk. There is
    /// deliberately no cancellation token: the caller's natural one would be
    /// <c>HttpContext.RequestAborted</c>, which would let a disconnecting client erase its own
    /// audit trail (ADR 0016 D6).
    /// </summary>
    public Task WriteAsync(SpoolEnvelope envelope) => WriteAsync(Prepare(envelope));

    private static async Task WriteDurablyAsync(string path, byte[] contents)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous
        };

        await using var stream = new FileStream(path, options);
        await stream.WriteAsync(contents);

        // The record has to reach the device, not just the OS page cache: a power loss after
        // WriteAsync returned would otherwise lose a record the caller was told was durable
        // (ADR 0020 D1). This fsync is what makes an audit write cost milliseconds.
        stream.Flush(flushToDisk: true);
    }

    private void RecoverOrphanedTemporaryFiles()
    {
        foreach (var orphan in Directory.EnumerateFiles(_spoolDirectory, $"*{SpoolFile.TemporaryExtension}"))
        {
            try
            {
                RecoverOrphan(orphan);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A leftover this instance cannot move or delete (a peer writer's in-flight
                // `.tmp`, an AV lock, a permissions issue) must not take the host down at
                // start-up; it is picked up again on the next restart.
            }
        }
    }

    private void RecoverOrphan(string temporaryPath)
    {
        List<(SpoolEnvelope Envelope, byte[] Bytes)> envelopes;
        try
        {
            envelopes = SpoolEnvelope.ManyFromUtf8Bytes(File.ReadAllBytes(temporaryPath));
        }
        catch (JsonException)
        {
            envelopes = [];
        }

        // A group is fsynced whole before any caller in it is told it is stored, so one that does
        // not parse whole was acknowledged to nobody, and goes like a truncated single record.
        if (envelopes.Count == 0)
        {
            File.Delete(temporaryPath);
            return;
        }

        var recordName = SpoolFile.NameFor(envelopes[0].Envelope);
        var name = envelopes.Count == 1 ? recordName : SpoolFile.GroupNameFor(recordName, envelopes.Count);
        File.Move(temporaryPath, Path.Combine(_spoolDirectory, name));
    }

    /// <summary>One record waiting for the fsync that will cover it, and the task its caller awaits.</summary>
    private sealed class PendingRecord(SpoolRecord record)
    {
        // Asynchronous continuations: a caller resumes on its own, never inside the commit of a later group.
        private readonly TaskCompletionSource _written = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SpoolRecord Record => record;

        public Task Written => _written.Task;

        public void Succeed() => _written.SetResult();

        public void Fail(Exception exception) => _written.SetException(exception);
    }
}
