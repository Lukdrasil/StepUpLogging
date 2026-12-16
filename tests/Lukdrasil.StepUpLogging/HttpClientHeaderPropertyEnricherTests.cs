using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;

namespace Lukdrasil.StepUpLogging.Tests;

/// <summary>
/// Pins that the header properties of an <c>IHttpClientFactory</c> header event carry the values of its rendered
/// header text, which .NET masks with the client's predicate. On .NET 10 the properties hold the raw values.
/// </summary>
public class HttpClientHeaderPropertyEnricherTests
{
    private const string ClientHandler = "System.Net.Http.HttpClient.billing.ClientHandler";
    private const string HeaderText = "Request Headers:\nUser-Agent: billing-client/1.0\nAuthorization: *\nAccept: text/plain, application/json\n";

    private sealed class PropertyFactory : ILogEventPropertyFactory
    {
        public LogEventProperty CreateProperty(string name, object? value, bool destructureObjects = false) =>
            new(name, new ScalarValue(value));
    }

    private static LogEventPropertyValue Raw(params string[] values) => new SequenceValue(values.Select(v => new ScalarValue(v)));

    private static LogEvent HeaderEvent(string sourceContext, string headerText) =>
        new(DateTimeOffset.UtcNow, LogEventLevel.Verbose, null,
            new MessageTemplateParser().Parse("{HttpHeadersLogValue:l}"),
            [
                new LogEventProperty("User-Agent", Raw("billing-client/1.0")),
                new LogEventProperty("Authorization", Raw("Bearer secret-token")),
                new LogEventProperty("Accept", Raw("text/plain", "application/json")),
                new LogEventProperty("HttpHeadersLogValue", new ScalarValue(headerText)),
                new LogEventProperty("SourceContext", new ScalarValue(sourceContext)),
            ]);

    private static LogEvent Enrich(LogEvent logEvent)
    {
        new HttpClientHeaderPropertyEnricher().Enrich(logEvent, new PropertyFactory());
        return logEvent;
    }

    [Fact]
    public void HeaderEvent_RawSensitiveValue_TakesTheMaskedValueOfTheHeaderText()
    {
        var logEvent = Enrich(HeaderEvent(ClientHandler, HeaderText));

        Assert.Equal(new ScalarValue("*"), logEvent.Properties["Authorization"]);
        Assert.DoesNotContain("secret-token", logEvent.Properties["Authorization"].ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void HeaderEvent_VisibleValues_TakeTheValueOfTheHeaderText()
    {
        var logEvent = Enrich(HeaderEvent(ClientHandler, HeaderText));

        Assert.Equal(new ScalarValue("billing-client/1.0"), logEvent.Properties["User-Agent"]);
        Assert.Equal(new ScalarValue("text/plain, application/json"), logEvent.Properties["Accept"]);
    }

    [Fact]
    public void LogicalHandlerHeaderEvent_RawSensitiveValue_IsMasked()
    {
        var logEvent = Enrich(HeaderEvent("System.Net.Http.HttpClient.billing.LogicalHandler", HeaderText));

        Assert.Equal(new ScalarValue("*"), logEvent.Properties["Authorization"]);
    }

    [Fact]
    public void EventFromAnotherSource_IsLeftUnchanged()
    {
        var logEvent = Enrich(HeaderEvent("MyApp.Http", HeaderText));

        Assert.Equal(Raw("Bearer secret-token").ToString(), logEvent.Properties["Authorization"].ToString());
    }

    [Fact]
    public void HeaderNotInTheText_IsLeftUnchanged()
    {
        var logEvent = Enrich(HeaderEvent(ClientHandler, "Request Headers:\nAuthorization: *\n"));

        Assert.Equal(Raw("billing-client/1.0").ToString(), logEvent.Properties["User-Agent"].ToString());
        Assert.Equal(new ScalarValue("*"), logEvent.Properties["Authorization"]);
    }
}
