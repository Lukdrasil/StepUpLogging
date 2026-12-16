using System.Runtime.CompilerServices;
using BenchmarkDotNet.Attributes;
using Serilog.Context;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging.Benchmarks;

/// <summary>
/// What <c>CaptureScopesOnException</c> (on by default, ADR 0038) adds to every exception thrown anywhere in the
/// process: <see cref="ThrowContextEnricher"/> subscribes to <c>FirstChanceException</c> once and records the
/// <c>LogContext</c> and execution context of each throw, whether or not the exception is ever logged. The row throws
/// and catches one exception with one <c>LogContext</c> property open. The subscription cannot be removed, so the
/// <c>false</c> case relies on BenchmarkDotNet running each parameter in its own process.
/// </summary>
[MemoryDiagnoser]
[BenchmarkCategory("Logging")]
public class ThrowContextBenchmarks
{
    private IDisposable? _scope;

    /// <summary>Whether the throw-site handler is subscribed.</summary>
    [Params(false, true)]
    public bool CaptureScopes { get; set; }

    /// <summary>Opens a <c>LogContext</c> property, subscribes the handler when asked, and checks that a throw is recorded.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _scope = LogContext.PushProperty("OrderId", 42);
        if (!CaptureScopes)
        {
            return;
        }

        RuntimeHelpers.RunClassConstructor(typeof(ThrowContextEnricher).TypeHandle);
        var thrown = CaughtException();
        var logEvent = BenchmarkFixtures.Event(LogEventLevel.Error, BenchmarkFixtures.OrderHandlerContext);
        var enriched = new LogEvent(logEvent.Timestamp, logEvent.Level, thrown, logEvent.MessageTemplate, []);
        new ThrowContextEnricher().Enrich(enriched, BenchmarkFixtures.PropertyFactory);
        BenchmarkFixtures.Require(enriched.Properties.ContainsKey("OrderId"), "the throw site's LogContext property was not recorded");
    }

    /// <summary>Closes the <c>LogContext</c> property.</summary>
    [GlobalCleanup]
    public void Cleanup() => _scope?.Dispose();

    /// <summary>Throws one exception and catches it in the same frame.</summary>
    [Benchmark]
    public int ThrowAndCatch() => CaughtException().HResult;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static InvalidOperationException CaughtException()
    {
        try
        {
            throw new InvalidOperationException("benchmark");
        }
        catch (InvalidOperationException exception)
        {
            return exception;
        }
    }
}
