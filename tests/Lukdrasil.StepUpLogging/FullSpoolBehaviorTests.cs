using System.Text.RegularExpressions;
using Lukdrasil.StepUpLogging.Audit.EncryptedSpool;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Lukdrasil.StepUpLogging.Tests;

/// <summary>
/// What <see cref="IAuditLogger{T}"/> does at the call site when the encrypted spool is full, by
/// <see cref="EncryptedSpoolOptions.FullSpoolBehavior"/> (ADR 0046). Every test resolves the logger from
/// the container <c>AddEncryptedSpoolAuditSink</c> builds, so the option's whole path is covered.
/// </summary>
public class FullSpoolBehaviorTests
{
    /// <summary>The audit logger of a host whose spool holds one record, filled before the test's own writes.</summary>
    private sealed class FullSpoolHost : IDisposable
    {
        private readonly TempSpoolDirectory _root = new();
        private readonly IHost _host;
        private readonly IServiceScope _scope;

        private FullSpoolHost(Action<EncryptedSpoolOptions>? configure)
        {
            var builder = TestHosts.NewBuilder();
            builder.AddStepUpLogging();
            builder.Services.AddSingleton<TimeProvider>(Time);
            builder.Services.AddSingleton<ILogger<EncryptedSpoolAuditSink>>(SinkLogger);
            builder.Services.AddSingleton<IAuditPayloadEncryptor, FakeAuditPayloadEncryptor>();
            builder.AddEncryptedSpoolAuditSink(options =>
            {
                SetRequiredOptions(options, _root);
                options.SpoolMaxEntries = 1;
                configure?.Invoke(options);
            });

            // Never started: the drain worker must not empty the spool behind the test's back.
            _host = builder.Build();
            _scope = _host.Services.CreateScope();
        }

        public FakeTimeProvider Time { get; } = new();

        public RecordingLogger<EncryptedSpoolAuditSink> SinkLogger { get; } = new();

        public IAuditLogger<FullSpoolBehaviorTests> AuditLogger =>
            _scope.ServiceProvider.GetRequiredService<IAuditLogger<FullSpoolBehaviorTests>>();

        private Spool Spool => _host.Services.GetRequiredService<Spool>();

        public static async Task<FullSpoolHost> CreateAsync(Action<EncryptedSpoolOptions>? configure = null)
        {
            var host = new FullSpoolHost(configure);
            await host.AuditLogger.AuditAsync(CancelOrder());
            return host;
        }

        public IReadOnlyList<Guid> SpooledEventIds() =>
            [.. Spool.ReadOldestFirst().Select(entry => entry.Envelope!.EventId)];

        /// <summary>Removes every record as the drain worker does once the endpoint has confirmed it.</summary>
        public void Drain()
        {
            foreach (var entry in Spool.ReadOldestFirst().ToArray())
            {
                Spool.Remove(entry);
            }
        }

        public void Dispose()
        {
            _scope.Dispose();
            _host.Dispose();
            _root.Dispose();
        }
    }

    private static AuditEvent CancelOrder() => AuditEvent.Denied("order.cancel", "user-42", "user");

    private static void SetRequiredOptions(EncryptedSpoolOptions options, TempSpoolDirectory root)
    {
        options.SpoolDirectory = Path.Combine(root.FullPath, "spool");
        options.EndpointBaseUrl = "https://audit.example/api";
        options.ModuleName = "orders-api";
        options.Version = "4.0.0";
    }

    private static void Drop(EncryptedSpoolOptions options) => options.FullSpoolBehavior = FullSpoolBehavior.Drop;

    private static void AssertCountedAsOneDrop(AuditMeterTotals meter)
    {
        Assert.Equal(1, meter.Total("audit_events_dropped_total"));
        Assert.Equal(1, meter.Total("audit_events_dropped_total", "outcome", nameof(AuditOutcome.Denied)));
        Assert.Equal(1, meter.Total("audit_spool_rejected_full_total"));
        Assert.Equal(0, meter.Total("audit_write_failures_total"));
        Assert.Equal(0, meter.Total("audit_events_total"));
    }

    [Fact]
    public void FullSpoolBehavior_DefaultsToThrow() =>
        Assert.Equal(FullSpoolBehavior.Throw, new EncryptedSpoolOptions().FullSpoolBehavior);

    [Fact]
    public async Task AuditAsync_FullSpoolWithDrop_ReturnsWithoutCompanionLog_AndCountsTheDrop()
    {
        using var host = await FullSpoolHost.CreateAsync(Drop);
        using var meter = new AuditMeterTotals();
        var companionLogged = false;

        await host.AuditLogger.AuditAsync(CancelOrder(), _ => companionLogged = true);

        Assert.False(companionLogged);
        AssertCountedAsOneDrop(meter);
        Assert.Single(host.SinkLogger.MessagesAt(LogLevel.Critical));
    }

    [Fact]
    public async Task AuditAsync_FullSpoolByDefault_ThrowsNamingTheRecordThatWasDropped()
    {
        using var host = await FullSpoolHost.CreateAsync();

        var dropped = await Assert.ThrowsAsync<AuditRecordDroppedException>(
            async () => await host.AuditLogger.AuditAsync(CancelOrder()));

        Assert.DoesNotContain(dropped.EventId, host.SpooledEventIds());
        Assert.Contains(dropped.EventId.ToString(), dropped.Message);
        Assert.Contains(dropped.EventId.ToString(), Assert.Single(host.SinkLogger.MessagesAt(LogLevel.Critical)));
    }

    [Fact]
    public async Task AuditAsync_FullSpoolByDefault_ThrowsWithoutInvokingTheCompanionLog()
    {
        using var host = await FullSpoolHost.CreateAsync();
        var companionLogged = false;

        await Assert.ThrowsAsync<AuditRecordDroppedException>(
            async () => await host.AuditLogger.AuditAsync(CancelOrder(), _ => companionLogged = true));

        Assert.False(companionLogged);
    }

    [Fact]
    public async Task AuditAsync_FullSpoolByDefault_CountsADropAndNotAWriteFailure()
    {
        using var host = await FullSpoolHost.CreateAsync();
        using var meter = new AuditMeterTotals();

        await Assert.ThrowsAsync<AuditRecordDroppedException>(
            async () => await host.AuditLogger.AuditAsync(CancelOrder()));

        AssertCountedAsOneDrop(meter);
    }

    [Fact]
    public async Task AuditAsync_FullSpoolWithThrow_LogsTheSameCriticalLinesAsDrop()
    {
        var withDrop = await CriticalLinesOfThreeDropsInTwoWindows(FullSpoolBehavior.Drop);
        var withThrow = await CriticalLinesOfThreeDropsInTwoWindows(FullSpoolBehavior.Throw);

        // The first drop by name, then the held one as a summary and the next window's first by name.
        Assert.Equal(3, withDrop.Count);
        Assert.Equal(withDrop, withThrow);
    }

    [Fact]
    public async Task AuditAsync_ByDefault_AfterRoomIsFreed_StoresTheRecordAndDoesNotThrow()
    {
        using var host = await FullSpoolHost.CreateAsync();
        var dropped = await Assert.ThrowsAsync<AuditRecordDroppedException>(
            async () => await host.AuditLogger.AuditAsync(CancelOrder()));
        host.Drain();
        using var meter = new AuditMeterTotals();
        var companionLogged = false;

        await host.AuditLogger.AuditAsync(CancelOrder(), _ => companionLogged = true);

        Assert.True(companionLogged);
        Assert.NotEqual(dropped.EventId, Assert.Single(host.SpooledEventIds()));
        Assert.Equal(1, meter.Total("audit_events_total"));
        Assert.Equal(0, meter.Total("audit_events_dropped_total"));
    }

    [Theory]
    [InlineData(FullSpoolBehavior.Throw, true)]
    [InlineData(FullSpoolBehavior.Drop, false)]
    public async Task AuditAsync_SinkReplacedAfterTheSpool_FollowsTheSpoolsOption(FullSpoolBehavior behavior, bool throws)
    {
        using var root = new TempSpoolDirectory();
        var builder = TestHosts.NewBuilder();
        builder.AddStepUpLogging();
        builder.Services.AddSingleton<IAuditPayloadEncryptor, FakeAuditPayloadEncryptor>();
        builder.AddEncryptedSpoolAuditSink(options =>
        {
            SetRequiredOptions(options, root);
            options.FullSpoolBehavior = behavior;
        });
        builder.Services.RemoveAll<IAuditEventSink>();
        builder.AddAuditLogging<DroppingAuditSink>(ServiceLifetime.Singleton);
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var auditLogger = scope.ServiceProvider.GetRequiredService<IAuditLogger<FullSpoolBehaviorTests>>();

        var thrown = await Record.ExceptionAsync(async () => await auditLogger.AuditAsync(CancelOrder()));

        Assert.Equal(throws, thrown is AuditRecordDroppedException);
        Assert.Equal(throws, thrown is not null);
    }

    private sealed class DroppingAuditSink : IAuditEventSink
    {
        public ValueTask<AuditWriteResult> WriteAsync(AuditEvent auditEvent) => ValueTask.FromResult(AuditWriteResult.Dropped);
    }

    /// <summary>The Critical lines of two drops in one window and one in the next.</summary>
    private static async Task<IReadOnlyList<string>> CriticalLinesOfThreeDropsInTwoWindows(FullSpoolBehavior behavior)
    {
        var spoolDirectory = string.Empty;
        using var host = await FullSpoolHost.CreateAsync(options =>
        {
            options.FullSpoolBehavior = behavior;
            spoolDirectory = options.SpoolDirectory;
        });

        await AuditIgnoringTheDrop(host);
        await AuditIgnoringTheDrop(host);
        host.Time.Advance(new EncryptedSpoolOptions().SpoolFullRecheckInterval);
        await AuditIgnoringTheDrop(host);

        return [.. host.SinkLogger.MessagesAt(LogLevel.Critical).Select(line => MaskWhatDiffersPerRun(line, spoolDirectory))];
    }

    /// <summary>The spooled size varies too: a timestamp's JSON leaves out its trailing zeros.</summary>
    private static string MaskWhatDiffersPerRun(string line, string spoolDirectory)
    {
        line = line.Replace(spoolDirectory, "<spool>");
        line = Regex.Replace(line, "[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}", "<id>");
        return Regex.Replace(line, @"\(\d+ of (\d+) bytes\)", "(<size> of $1 bytes)");
    }

    private static async Task AuditIgnoringTheDrop(FullSpoolHost host)
    {
        try
        {
            await host.AuditLogger.AuditAsync(CancelOrder());
        }
        catch (AuditRecordDroppedException)
        {
        }
    }
}
