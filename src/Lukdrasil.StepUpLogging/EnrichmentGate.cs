using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging;

/// <summary>
/// Decides whether the Verbose root pipeline enriches an event (ADR 0026). An event no sink will
/// export is dropped before the root enrichers run: its level is below the live step-up switch, below
/// <c>StepUpLevel</c> (the lowest level the pre-error buffer holds), below <c>Error</c> (the trigger
/// and the buffer flush read it), and it carries neither the immediate nor the request-summary marker. With
/// <paramref name="off"/> set it accepts every event and drops none (ADR 0026 D2). One instance, registered by
/// <c>AddStepUpLogging</c>, serves the pipeline and the request middleware, so both make the same decision.
/// </summary>
internal sealed class EnrichmentGate(LoggingLevelSwitch levelSwitch, LogEventLevel stepUpLevel, CategoryPolicy? categories = null, bool off = false)
{
    // The last event Needs rejected on this thread. Serilog runs the enrichers, the sinks and so StepUpSink on
    // the calling thread, so StepUpSink finds out through TakeSkipped that no enricher ran on its event. One slot:
    // a nested rejection (a root filter or SelfLog handler that logs) replaces it (ADR 0026 D3).
    [ThreadStatic]
    private static LogEvent? _skipped;

    public bool Needs(LogEvent logEvent)
    {
        if (off || Accepts(logEvent)) return true;
        _skipped = logEvent;
        return false;
    }

    /// <summary>Takes the event the gate last rejected on this thread when it is <paramref name="logEvent"/>.</summary>
    internal static bool TakeSkipped(LogEvent logEvent)
    {
        if (!ReferenceEquals(_skipped, logEvent)) return false;
        _skipped = null;
        return true;
    }

    /// <summary>
    /// Whether no sink can use an event of <paramref name="level"/> from <paramref name="sourceContext"/> that carries
    /// no marker yet: it is below the floor and its source is not in <c>AlwaysExportCategories</c>, which would mark it
    /// immediate. Never true while the gate is off.
    /// </summary>
    internal bool Drops(LogEventLevel level, string sourceContext)
        => !off && level < Floor() && categories?.AlwaysExports(sourceContext) != true;

    private bool Accepts(LogEvent logEvent)
        => logEvent.Level >= Floor()
           || LogProperties.HasFlag(logEvent, LogProperties.IsImmediate)
           || LogProperties.HasFlag(logEvent, LogProperties.IsRequestSummary);

    private LogEventLevel Floor() => (LogEventLevel)Math.Min(
        Math.Min((int)levelSwitch.MinimumLevel, (int)stepUpLevel),
        (int)LogEventLevel.Error);

    /// <summary>
    /// Returns the gate for one <c>AddStepUpLogging</c> call. A consumer root sink (the configure hook) sees every
    /// Verbose event, so the hook turns the gate off.
    /// </summary>
    internal static EnrichmentGate For(
        LoggingLevelSwitch levelSwitch,
        LogEventLevel stepUpLevel,
        CategoryPolicy categories,
        Action<IServiceProvider, LoggerConfiguration>? configure)
        => new(levelSwitch, stepUpLevel, categories, off: configure is not null);
}
