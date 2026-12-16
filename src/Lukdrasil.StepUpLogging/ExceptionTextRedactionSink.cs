using Serilog.Core;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging;

/// <summary>
/// The entry of an output logger under <see cref="StepUpLoggingOptions.RedactLogEventProperties"/> (ADR 0022 D2
/// amendment): an enricher cannot replace <see cref="LogEvent.Exception"/>, so an event whose exception message, stack
/// trace or full text holds a redaction match is passed to <paramref name="outputs"/> as a copy carrying a
/// <see cref="RedactedException"/>. Every other event is passed on unchanged, with its original exception. The root
/// sinks report the original event to <see cref="CompletionReceipt"/> before or after writing it here, so a copy
/// counts as exported like the original (ADR 0043 D3).
/// </summary>
internal sealed class ExceptionTextRedactionSink(Serilog.ILogger outputs, CompiledRedactionPatterns patterns) : ILogEventSink, IDisposable
{
    public void Emit(LogEvent logEvent) => outputs.Write(Redacted(logEvent));

    private LogEvent Redacted(LogEvent logEvent)
    {
        if (logEvent.Exception is not { } exception) return logEvent;

        var message = exception.Message;
        var stackTrace = exception.StackTrace;
        var text = exception.ToString();
        var redactedMessage = patterns.Redact(message);
        var redactedStackTrace = stackTrace is null ? null : patterns.Redact(stackTrace);
        var redactedText = patterns.Redact(text);
        if (string.Equals(redactedMessage, message, StringComparison.Ordinal)
            && string.Equals(redactedStackTrace, stackTrace, StringComparison.Ordinal)
            && string.Equals(redactedText, text, StringComparison.Ordinal))
        {
            return logEvent;
        }

        return new LogEvent(
            logEvent.Timestamp,
            logEvent.Level,
            new RedactedException(redactedMessage, redactedStackTrace, redactedText),
            logEvent.MessageTemplate,
            logEvent.Properties.Select(p => new LogEventProperty(p.Key, p.Value)),
            logEvent.TraceId ?? default,
            logEvent.SpanId ?? default);
    }

    public void Dispose() => (outputs as IDisposable)?.Dispose();
}
