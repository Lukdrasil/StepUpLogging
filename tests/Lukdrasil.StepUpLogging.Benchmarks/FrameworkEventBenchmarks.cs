using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Lukdrasil.StepUpLogging.Benchmarks;

/// <summary>
/// What a framework log call costs that a built-in framework category default (ADR 0029) drops: an ASP.NET Core
/// hosting Information event and a routing Debug event, both under a default with a Warning floor that is not kept
/// in the pre-error buffer, so neither is ever exported or held outside Diagnostic mode. <c>Default</c> is the
/// library as it is: the root is Verbose, so <c>ILogger.IsEnabled</c> is true and Serilog builds each event before
/// <see cref="StepUpSink"/> drops it. <c>RootOverride</c> adds <c>Serilog:MinimumLevel:Override</c> entries at
/// Warning for the two categories, which the root reads, so Serilog drops the call before building the event: the
/// cost the library would have if it raised the root for these categories itself.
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
        [FrameworkScenario.RootOverride] =
        [
            KeyValuePair.Create<string, string?>($"Serilog:MinimumLevel:Override:{HostingCategory}", "Warning"),
            KeyValuePair.Create<string, string?>("Serilog:MinimumLevel:Override:Microsoft.AspNetCore.Routing", "Warning"),
        ],
    };

    private IHost _host = null!;
    private Microsoft.Extensions.Logging.ILogger _hosting = null!;
    private Microsoft.Extensions.Logging.ILogger _routing = null!;

    /// <summary>The root's minimum level for the two framework categories.</summary>
    public enum FrameworkScenario
    {
        /// <summary>No option changed: the root is Verbose for every category.</summary>
        Default,

        /// <summary><c>Serilog:MinimumLevel:Override</c> at Warning for the hosting and routing categories.</summary>
        RootOverride,
    }

    /// <summary>The root's minimum level for the two framework categories.</summary>
    [Params(FrameworkScenario.Default, FrameworkScenario.RootOverride)]
    public FrameworkScenario Scenario { get; set; }

    /// <summary>Builds the host and checks that neither call is exported and that only <c>Default</c> reports the levels enabled.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _host = BenchmarkFixtures.BuildHost(ScenarioSettings[Scenario]);
        var factory = _host.Services.GetRequiredService<ILoggerFactory>();
        _hosting = factory.CreateLogger(HostingCategory);
        _routing = factory.CreateLogger(RoutingCategory);

        var built = Scenario == FrameworkScenario.Default;
        BenchmarkFixtures.Require(_hosting.IsEnabled(LogLevel.Information) == built, "the hosting Information level is not enabled exactly in the Default scenario");
        BenchmarkFixtures.Require(_routing.IsEnabled(LogLevel.Debug) == built, "the routing Debug level is not enabled exactly in the Default scenario");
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
