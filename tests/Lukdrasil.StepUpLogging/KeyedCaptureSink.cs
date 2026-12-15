using System.Collections.Concurrent;
using Serilog;
using Serilog.Configuration;
using Serilog.Core;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging.Tests;

public static class KeyedCaptureSink
{
    private static readonly ConcurrentDictionary<string, ConcurrentQueue<LogEvent>> Captured = new();
    private static readonly ConcurrentDictionary<string, int> Disposed = new();

    public static LoggerConfiguration StepUpCapture(this LoggerSinkConfiguration sinkConfiguration, string key, LoggingLevelSwitch? levelSwitch = null)
        => sinkConfiguration.Sink(new Sink(Captured.GetOrAdd(key, _ => new ConcurrentQueue<LogEvent>())), levelSwitch: levelSwitch);

    /// <summary>Audit-sink form of <c>StepUpCapture</c>: captures the events an audit sink receives under <paramref name="key"/>.</summary>
    public static LoggerConfiguration StepUpAuditCapture(
        this LoggerAuditSinkConfiguration auditSinkConfiguration,
        string key,
        LogEventLevel restrictedToMinimumLevel = LevelAlias.Minimum,
        LoggingLevelSwitch? levelSwitch = null)
        => auditSinkConfiguration.Sink(new AuditSink(key, Captured.GetOrAdd(key, _ => new ConcurrentQueue<LogEvent>())), restrictedToMinimumLevel, levelSwitch);

    /// <summary>Records a snapshot of every event that reaches the root logger under <paramref name="key"/>, without filtering any.</summary>
    public static LoggerConfiguration RootProbe(this LoggerFilterConfiguration filterConfiguration, string key)
    {
        var events = Captured.GetOrAdd(key, _ => new ConcurrentQueue<LogEvent>());
        return filterConfiguration.ByIncludingOnly(logEvent =>
        {
            events.Enqueue(Snapshot(logEvent));
            return true;
        });
    }

    public static int Count(string key, string token)
        => Captured.TryGetValue(key, out var events)
            ? events.Count(e => e.RenderMessage().Contains(token, StringComparison.Ordinal))
            : 0;

    public static LogEvent[] Events(string key)
        => Captured.TryGetValue(key, out var events) ? events.ToArray() : [];

    /// <summary>How many times the audit sinks capturing under <paramref name="key"/> were disposed.</summary>
    public static int DisposeCount(string key) => Disposed.GetValueOrDefault(key);

    public static void Forget(string key)
    {
        Captured.TryRemove(key, out _);
        Disposed.TryRemove(key, out _);
    }

    private static LogEvent Snapshot(LogEvent logEvent)
        => new(
            logEvent.Timestamp,
            logEvent.Level,
            logEvent.Exception,
            logEvent.MessageTemplate,
            logEvent.Properties.Select(p => new LogEventProperty(p.Key, p.Value)));

    private sealed class Sink(ConcurrentQueue<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent) => events.Enqueue(logEvent);
    }

    private sealed class AuditSink(string key, ConcurrentQueue<LogEvent> events) : ILogEventSink, IDisposable
    {
        public void Emit(LogEvent logEvent) => events.Enqueue(logEvent);

        public void Dispose() => Disposed.AddOrUpdate(key, 1, (_, count) => count + 1);
    }
}
