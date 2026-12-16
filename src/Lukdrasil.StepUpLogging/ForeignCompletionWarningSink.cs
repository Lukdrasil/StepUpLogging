using Serilog.Core;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging;

/// <summary>
/// Writes one Warning to the bypass logger the first time the root pipeline sees a foreign completion event: a
/// <see cref="CompletionReceipt.SourceContext"/> event that StepUp's request middleware did not write, most likely
/// from an app's own <c>UseSerilogRequestLogging</c>. The event itself is exported or dropped as any other.
/// </summary>
/// <remarks>
/// Serilog.AspNetCore calls the middleware's enricher and then writes the event in the same synchronous call, and the
/// root sinks run synchronously in that write (ADR 0043 D3). <see cref="NoteOwnCompletion"/> sets an
/// <see cref="AsyncLocal{T}"/> inside the async <c>Invoke</c> of StepUp's request logging middleware, so the mark holds
/// for StepUp's own completion event and ends when that <c>Invoke</c> returns: a root filter that drops the event
/// leaves no mark for another middleware's completion event, which is written outside that call.
/// </remarks>
internal sealed class ForeignCompletionWarningSink(Serilog.ILogger bypassLogger) : ILogEventSink, IDisposable
{
    internal const string Template =
        "A request completion event was written outside UseStepUpRequestLogging, most likely by UseSerilogRequestLogging: it duplicates the StepUp request log without its redaction or gating. Remove UseSerilogRequestLogging. This warning is written once.";

    private static readonly AsyncLocal<bool> OwnCompletion = new();

    private int _warned;
    private bool _disposed;

    /// <summary>Marks the completion event written by the current invocation of StepUp's middleware as StepUp's own.</summary>
    internal static void NoteOwnCompletion() => OwnCompletion.Value = true;

    public void Emit(LogEvent logEvent)
    {
        if (_disposed || OwnCompletion.Value || !CompletionReceipt.IsCompletion(logEvent)) return;

        if (Interlocked.Exchange(ref _warned, 1) == 0)
        {
            bypassLogger.Warning(Template);
        }
    }

    /// <summary>Stops warning; the target is the bypass logger, owned by the controller.</summary>
    public void Dispose() => _disposed = true;
}
