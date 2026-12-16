using Serilog.Core;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging;

/// <summary>
/// Gives each header property of an <c>IHttpClientFactory</c> header event (<c>System.Net.Http.HttpClient.*</c>,
/// EventId 102 and 103) the value its line in the event's <c>HttpHeadersLogValue</c> text shows. .NET writes that
/// text with the client's <c>ShouldRedactHeaderValue</c> predicate (ADR 0048), but on .NET 10 it also attaches one
/// property per header with the raw values, so a structured output exported an <c>Authorization</c> value the
/// rendered message masked. A header with no line in the text is left unchanged.
/// </summary>
internal sealed class HttpClientHeaderPropertyEnricher : ILogEventEnricher
{
    private const string HeaderTextProperty = "HttpHeadersLogValue";
    private const string HttpClientCategoryPrefix = "System.Net.Http.HttpClient.";

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        if (logEvent.Properties.GetValueOrDefault(HeaderTextProperty) is not ScalarValue { Value: string text }
            || logEvent.Properties.GetValueOrDefault("SourceContext") is not ScalarValue { Value: string source }
            || !source.StartsWith(HttpClientCategoryPrefix, StringComparison.Ordinal))
        {
            return;
        }

        foreach (var line in text.Split('\n'))
        {
            var separator = line.IndexOf(": ", StringComparison.Ordinal);
            if (separator <= 0) continue;

            var name = line[..separator];
            if (logEvent.Properties.ContainsKey(name))
            {
                logEvent.AddOrUpdateProperty(propertyFactory.CreateProperty(name, line[(separator + 2)..].TrimEnd('\r')));
            }
        }
    }
}
