using System.Net;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

namespace Lukdrasil.StepUpLogging.Benchmarks;

/// <summary>
/// What one call through an <c>IHttpClientFactory</c> client costs, against an in-memory handler so no socket is in
/// the number. The factory's logging handlers write two Information and two Trace header events per call under
/// <c>System.Net.Http.HttpClient</c>, a framework category default (ADR 0029) that drops all four. <c>PlainSerilog</c>
/// is an application's own Serilog logger at Information with that category overridden to Warning, which never
/// builds them. <c>StepUp</c> is the library as it
/// is: the root cutoff (ADR 0049) drops all four before they are built. <c>StepUpRootVerbose</c> adds
/// <c>Serilog:MinimumLevel:Override:System.Net.Http.HttpClient</c> at Verbose, which replaces the cutoff, so all four
/// are built and the header masking predicate (ADR 0048) runs per header: the cost before ADR 0049.
/// <c>StepUpOutboundSummary</c> turns <c>AlwaysLogOutboundRequestSummary</c> on.
/// </summary>
[MemoryDiagnoser]
[BenchmarkCategory("Logging")]
public class OutboundCallBenchmarks
{
    private const string ClientName = "bench";
    private const string ClientHandlerCategory = $"System.Net.Http.HttpClient.{ClientName}.ClientHandler";
    private static readonly Uri RequestUri = new("http://api.example.com/api/orders/42?page=2");

    private static readonly Dictionary<OutboundScenario, KeyValuePair<string, string?>[]> ScenarioSettings = new()
    {
        [OutboundScenario.StepUp] = [],
        [OutboundScenario.StepUpRootVerbose] = [KeyValuePair.Create<string, string?>("Serilog:MinimumLevel:Override:System.Net.Http.HttpClient", "Verbose")],
        [OutboundScenario.StepUpOutboundSummary] = [BenchmarkFixtures.StepUpSetting("AlwaysLogOutboundRequestSummary", "true")],
    };

    private readonly NullLogEventSink _plainEvents = new();
    private IHost _host = null!;
    private HttpClient _client = null!;

    /// <summary>The logging the host is built with.</summary>
    public enum OutboundScenario
    {
        /// <summary>A plain Serilog logger at Information, <c>System.Net.Http.HttpClient</c> at Warning, through <c>AddSerilog</c>, without the library.</summary>
        PlainSerilog,

        /// <summary><c>AddStepUpLogging()</c> with no option changed.</summary>
        StepUp,

        /// <summary><c>AddStepUpLogging()</c> with <c>Serilog:MinimumLevel:Override:System.Net.Http.HttpClient</c> at Verbose, replacing the cutoff.</summary>
        StepUpRootVerbose,

        /// <summary><c>AddStepUpLogging()</c> with <c>AlwaysLogOutboundRequestSummary</c> on.</summary>
        StepUpOutboundSummary,
    }

    /// <summary>The logging the host is built with.</summary>
    [Params(OutboundScenario.PlainSerilog, OutboundScenario.StepUp, OutboundScenario.StepUpRootVerbose, OutboundScenario.StepUpOutboundSummary)]
    public OutboundScenario Scenario { get; set; }

    /// <summary>How many custom request headers the call carries on top of Accept, User-Agent and Authorization.</summary>
    [Params(0, 8)]
    public int ExtraRequestHeaders { get; set; }

    /// <summary>Builds the host and the client and checks what one call exports and whether the header events are built.</summary>
    [GlobalSetup]
    public async Task Setup()
    {
        _host = Scenario == OutboundScenario.PlainSerilog
            ? PlainHost()
            : BenchmarkFixtures.BuildHost(ScenarioSettings[Scenario], services: AddClient);
        _client = _host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName);
        _client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("OrderService/1.4 (+https://example.com)");
        _client.DefaultRequestHeaders.Authorization = new("Bearer", "eyJhbGciOiJIUzI1NiJ9.e30.c2lnbmF0dXJl");
        foreach (var index in Enumerable.Range(0, ExtraRequestHeaders))
        {
            _client.DefaultRequestHeaders.Add($"X-Custom-{index}", $"custom value {index}");
        }

        var headerEventsBuilt = _host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(ClientHandlerCategory).IsEnabled(LogLevel.Trace);
        BenchmarkFixtures.Require(headerEventsBuilt == (Scenario == OutboundScenario.StepUpRootVerbose), "the Trace header events are built in a scenario other than the root override at Verbose");

        var expected = Scenario == OutboundScenario.StepUpOutboundSummary ? 1 : 0;
        var before = BenchmarkFixtures.ExportedEvents.Received + _plainEvents.Received;
        await Call();
        var exported = BenchmarkFixtures.ExportedEvents.Received + _plainEvents.Received - before;
        BenchmarkFixtures.Require(exported == expected, $"one call exported {exported} events, expected {expected}");
    }

    /// <summary>Disposes the client and the host.</summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        _client.Dispose();
        _host.Dispose();
    }

    /// <summary>One GET through the factory client, reading the empty response.</summary>
    [Benchmark]
    public async Task Call()
    {
        using var response = await _client.GetAsync(RequestUri);
    }

    private IHost PlainHost()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSerilog(new LoggerConfiguration().MinimumLevel.Information().MinimumLevel.Override("System.Net.Http.HttpClient", Serilog.Events.LogEventLevel.Warning).WriteTo.Sink(_plainEvents).CreateLogger(), dispose: true);
        AddClient(builder.Services);
        return builder.Build();
    }

    private static void AddClient(IServiceCollection services) =>
        services.AddHttpClient(ClientName).ConfigurePrimaryHttpMessageHandler(() => new OkHandler());

    private sealed class OkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent([]),
            };
            response.Content.Headers.ContentType = new("application/json");
            response.Headers.Date = DateTimeOffset.UnixEpoch;
            response.Headers.Server.ParseAdd("bench/1.0");
            return Task.FromResult(response);
        }
    }
}
