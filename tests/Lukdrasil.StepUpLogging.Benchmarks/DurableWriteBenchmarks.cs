using BenchmarkDotNet.Attributes;
using Lukdrasil.StepUpLogging.Audit.EncryptedSpool;

namespace Lukdrasil.StepUpLogging.Benchmarks;

/// <summary>
/// Durable writes per second with one, eight and 64 writers (ADR 0020 D1). Every write is covered
/// by an fsync, so what this shows is how far concurrent writers share one: a lone writer pays a
/// whole fsync per record, and the cost per record should fall as writers are added. The spool lives under the build output, or <see cref="SpoolBenchmarkSupport.SpoolRootVariable"/>
/// when set — never on a RAM disk, where there is no fsync to wait for.
/// </summary>
[MemoryDiagnoser]
[BenchmarkCategory("Disk")]
public class DurableWriteBenchmarks
{
    private const int RecordCount = 256;

    private string _spoolDirectory = null!;
    private EncryptedSpoolAuditSink _sink = null!;

    /// <summary>How many writers share the records between them.</summary>
    [Params(1, 8, 64)]
    public int Writers { get; set; }

    /// <summary>Opens a sink over a spool no cap can fill during the run.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _spoolDirectory = SpoolBenchmarkSupport.FreshSpoolDirectory(nameof(DurableWriteBenchmarks));
        var options = SpoolBenchmarkSupport.OptionsFor(_spoolDirectory);
        options.SpoolMaxEntries = int.MaxValue;
        options.SpoolMaxBytes = long.MaxValue;

        _sink = SpoolBenchmarkSupport.SinkFor(options);
    }

    /// <summary>Disposes the sink and removes its spool.</summary>
    [GlobalCleanup]
    public void Cleanup() => SpoolBenchmarkSupport.Discard(_sink, _spoolDirectory);

    /// <summary>Writes <see cref="RecordCount"/> records split across the writers; reported per record, so its inverse is writes per second.</summary>
    [Benchmark(OperationsPerInvoke = RecordCount)]
    public Task WriteRecords() =>
        Task.WhenAll(Enumerable.Range(0, Writers).Select(_ => Task.Run(WriteOwnShareAsync)));

    private async Task WriteOwnShareAsync()
    {
        for (var i = 0; i < RecordCount / Writers; i++)
        {
            await _sink.WriteAsync(SpoolBenchmarkSupport.AuditedOperation());
        }
    }
}
