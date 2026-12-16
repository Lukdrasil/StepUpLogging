using Microsoft.AspNetCore.Http;
using Serilog.Core;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging;

/// <summary>
/// Applies <see cref="CompiledRedactionPatterns.Redact(string)"/> to the path-bearing properties of
/// every event, whatever <see cref="StepUpLoggingOptions.RedactLogEventProperties"/> is set to:
/// <c>RequestPath</c> on any event, which the hosting log scope pushes onto <c>LogContext</c>, and
/// <c>Path</c> on <c>Microsoft.AspNetCore.Hosting.Diagnostics</c> events. The <c>QueryString</c> of those events
/// gets <see cref="RequestQueryRedaction.Redact"/>. The <c>Uri</c> of <c>System.Net.Http.HttpClient.*</c> events, the
/// outbound request whose query .NET already masks, gets the patterns too. A <see cref="string"/>, <see cref="PathString"/>,
/// <see cref="QueryString"/> or <see cref="Uri"/> value is replaced by the redacted string only when something was
/// redacted.
/// </summary>
internal sealed class PathPropertyRedactionEnricher(CompiledRedactionPatterns patterns, StepUpSettings settings) : ILogEventEnricher
{
    private const string HostingDiagnostics = "Microsoft.AspNetCore.Hosting.Diagnostics";
    private const string HttpClientCategoryPrefix = "System.Net.Http.HttpClient.";

    private readonly Func<string, string> _redactPath = patterns.Redact;
    private readonly Func<string, string> _redactQuery = query => RequestQueryRedaction.Redact(query, settings.SensitiveQueryParameters, patterns);

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        Redact(logEvent, propertyFactory, "RequestPath", _redactPath);

        if (logEvent.Properties.GetValueOrDefault("SourceContext") is not ScalarValue { Value: string source })
        {
            return;
        }

        if (source == HostingDiagnostics)
        {
            Redact(logEvent, propertyFactory, "Path", _redactPath);
            Redact(logEvent, propertyFactory, LogProperties.QueryString, _redactQuery);
        }
        else if (source.StartsWith(HttpClientCategoryPrefix, StringComparison.Ordinal))
        {
            Redact(logEvent, propertyFactory, "Uri", _redactPath);
        }
    }

    private static void Redact(LogEvent logEvent, ILogEventPropertyFactory propertyFactory, string name, Func<string, string> redact)
    {
        var scalar = logEvent.Properties.GetValueOrDefault(name) as ScalarValue;
        if (scalar?.Value is not (string or PathString or QueryString or Uri))
        {
            return;
        }

        var original = scalar.Value.ToString()!;
        var redacted = redact(original);
        if (!string.Equals(redacted, original, StringComparison.Ordinal))
        {
            logEvent.AddOrUpdateProperty(propertyFactory.CreateProperty(name, redacted));
        }
    }
}
