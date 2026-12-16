using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Lukdrasil.StepUpLogging.Benchmarks;

/// <summary>
/// What a framework log call costs that a built-in framework category default (ADR 0029) drops: an ASP.NET Core
/// hosting Information event and a routing Debug event, both under a default with a Warning floor that is not kept
/// in the pre-error buffer, so neither is ever exported or held outside Diagnostic mode. <c>Default</c> is the
/// library as it is: the root cutoff (ADR 0049) makes <c>ILogger.IsEnabled</c> false for both, so Serilog drops the
/// call before building the event. <c>RootVerbose</c> adds <c>Serilog:MinimumLevel:Override</c> entries at Verbose
/// for the two categories, which replace the cutoffs, so Serilog builds each event before <see cref="StepUpSink"/>
/// drops it: the cost before ADR 0049.
/// </summary>
[MemoryDiagnoser]
[BenchmarkCategory("Logging")]
public class FrameworkEventBenchmarks
{
    private const string HostingCategory = "Microsoft.AspNetCore.Hosting.Diagnostics";
    private const string RoutingCategory = "Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware";
    private const string RequestStartingTemplate = "Request starting {Protocol} {Method} {Scheme}://{Host}{PathBase}{Path}{QueryString} - {ContentType} {ContentLength}";
    private const string EndpointMatchedTemplate = "Request matched endpoint '{EndpointName}'";

    private static readonly Dictionary<FrameworkScenario, KeyValuePair<string, string?>[]> ScenarioSettings = new()
    {
        [FrameworkScenario.Default] = [],
        [FrameworkScenario.RootVerbose] =
        [
            KeyValuePair.Create<string, string?>($"Serilog:MinimumLevel:Override:{HostingCategory}", "Verbose"),
            KeyValuePair.Create<string, string?>("Serilog:MinimumLevel:Override:Microsoft.AspNetCore.Routing", "Verbose"),
        ],
    };

    private IHost _host = null!;
    private Microsoft.Extensions.Logging.ILogger _hosting = null!;
    private Microsoft.Extensions.Logging.ILogger _routing = null!;

    /// <summary>The root's minimum level for the two framework categories.</summary>
    public enum FrameworkScenario
    {
        /// <summary>No option changed: the root cutoffs drop both calls below Warning.</summary>
        Default,

        /// <summary><c>Serilog:MinimumLevel:Override</c> at Verbose for the hosting and routing categories, replacing the cutoffs.</summary>
        RootVerbose,
    }

    /// <summary>The root's minimum level for the two framework categories.</summary>
    [Params(FrameworkScenario.Default, FrameworkScenario.RootVerbose)]
    public FrameworkScenario Scenario { get; set; }

    /// <summary>Builds the host and checks that neither call is exported and that only <c>RootVerbose</c> reports the levels enabled.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _host = BenchmarkFixtures.BuildHost(ScenarioSettings[Scenario]);
        var factory = _host.Services.GetRequiredService<ILoggerFactory>();
        _hosting = factory.CreateLogger(HostingCategory);
        _routing = factory.CreateLogger(RoutingCategory);

        var built = Scenario == FrameworkScenario.RootVerbose;
        BenchmarkFixtures.Require(_hosting.IsEnabled(LogLevel.Information) == built, "the hosting Information level is not enabled exactly in the RootVerbose scenario");
        BenchmarkFixtures.Require(_routing.IsEnabled(LogLevel.Debug) == built, "the routing Debug level is not enabled exactly in the RootVerbose scenario");
        BenchmarkFixtures.Require(BenchmarkFixtures.ExportedBy(HostingRequestStarting) == 0, "the hosting Information event was exported");
        BenchmarkFixtures.Require(BenchmarkFixtures.ExportedBy(RoutingEndpointMatched) == 0, "the routing Debug event was exported");
    }

    /// <summary>Disposes the host.</summary>
    [GlobalCleanup]
    public void Cleanup() => _host.Dispose();

    /// <summary>The shape of ASP.NET Core's "Request starting" Information event: nine properties.</summary>
    [Benchmark]
    public void HostingRequestStarting() =>
        _hosting.LogInformation(RequestStartingTemplate, "HTTP/1.1", "GET", "https", "api.example.com", "", "/api/orders/42", "?page=2", "application/json", 128);

    /// <summary>The shape of the routing middleware's "Request matched endpoint" Debug event: one property.</summary>
    [Benchmark]
    public void RoutingEndpointMatched() =>
        _routing.LogDebug(EndpointMatchedTemplate, "HTTP: GET /api/orders/{id}");
}
