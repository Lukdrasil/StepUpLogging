using Serilog.Core;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging;

/// <summary>
/// Writes one Warning to the bypass logger the first time the root pipeline sees a foreign completion event: a
/// <see cref="CompletionReceipt.SourceContext"/> event that StepUp's request middleware did not write, most likely
/// from an app's own <c>UseSerilogRequestLogging</c>. The event itself is exported or dropped as any other.
/// </summary>
/// <remarks>
/// Serilog.AspNetCore calls the middleware's enricher and then writes the event on the same thread, and the root
/// sinks run synchronously in that write (ADR 0043 D3), so <see cref="NoteOwnCompletion"/> marks the next completion
/// event on the thread as StepUp's.
/// </remarks>
internal sealed class ForeignCompletionWarningSink(Serilog.ILogger bypassLogger) : ILogEventSink, IDisposable
{
    internal const string Template =
        "A request completion event was written outside UseStepUpRequestLogging, most likely by UseSerilogRequestLogging: it duplicates the StepUp request log without its redaction or gating. Remove UseSerilogRequestLogging. This warning is written once.";

    [ThreadStatic]
    private static bool _ownCompletionPending;

    private int _warned;
    private bool _disposed;

    /// <summary>Marks the next completion event written on this thread as StepUp's own.</summary>
    internal static void NoteOwnCompletion() => _ownCompletionPending = true;

    public void Emit(LogEvent logEvent)
    {
        if (_disposed || !CompletionReceipt.IsCompletion(logEvent)) return;

        if (_ownCompletionPending)
        {
            _ownCompletionPending = false;
            return;
        }

        if (Interlocked.Exchange(ref _warned, 1) == 0)
        {
            bypassLogger.Warning(Template);
        }
    }

    /// <summary>Stops warning; the target is the bypass logger, owned by the controller.</summary>
    public void Dispose() => _disposed = true;
}
