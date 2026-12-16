using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging.Tests;

/// <summary>
/// The values of sensitive query parameters are masked, name kept, in every query the library writes for an inbound
/// request, with or without <c>RedactionRegexes</c>: the completion event <c>QueryString</c>, the request summary, the
/// <c>LogRequest</c> span <c>http.target</c> and the <c>QueryString</c> of <c>Microsoft.AspNetCore.Hosting.Diagnostics</c> events.
/// </summary>
public class SensitiveQueryParameterTests
{
    private const string HostingDiagnostics = "Microsoft.AspNetCore.Hosting.Diagnostics";

    private sealed record Captured(LogEvent[] Events, List<Activity> LogRequestSpans)
    {
        public LogEvent Completion => Assert.Single(Events, e => Scalar(e, "SourceContext") == CompletionReceipt.SourceContext);

        public LogEvent Summary => Assert.Single(Events, e => e.Properties.TryGetValue(LogProperties.IsRequestSummary, out var v) && v is ScalarValue { Value: true });

        public LogEvent[] Hosting => [.. Events.Where(e => Scalar(e, "SourceContext") == HostingDiagnostics && e.Properties.ContainsKey(LogProperties.QueryString))];

        public string? HttpTarget => Assert.Single(LogRequestSpans).GetTagItem("http.target") as string;
    }

    private static string? Scalar(LogEvent e, string name)
        => e.Properties.TryGetValue(name, out var value) && value is ScalarValue { Value: { } v } ? v.ToString() : null;

    private static async Task<Captured> SendAsync(string pathAndQuery, params (string Key, string Value)[] overrides)
    {
        var captureKey = Guid.NewGuid().ToString("N");
        var path = pathAndQuery.Split('?')[0];
        var settings = new Dictionary<string, string?>
        {
            ["SerilogStepUp:EnableOtlpExporter"] = "false",
            ["SerilogStepUp:Mode"] = "Auto",
            ["SerilogStepUp:BaseLevel"] = "Information",
            ["SerilogStepUp:StepUpLevel"] = "Information",
            ["SerilogStepUp:AlwaysLogRequestSummary"] = "true",
            ["SerilogStepUp:FrameworkCategoryDefaults"] = "None",
            ["Serilog:Using:0"] = typeof(KeyedCaptureSink).Assembly.GetName().Name,
            ["Serilog:WriteTo:0:Name"] = nameof(KeyedCaptureSink.StepUpCapture),
            ["Serilog:WriteTo:0:Args:key"] = captureKey,
        };
        foreach (var (key, value) in overrides)
        {
            settings["SerilogStepUp:" + key] = value;
        }

        var spans = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == StepUpLoggingExtensions.RequestLoggingActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a =>
            {
                if (a.OperationName == "LogRequest" && (a.GetTagItem("http.target") as string ?? string.Empty).StartsWith(path, StringComparison.Ordinal))
                {
                    lock (spans) spans.Add(a);
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(settings);
            builder.AddStepUpLogging();
            await using (var app = builder.Build())
            {
                app.UseStepUpRequestLogging();
                app.MapGet(path, () => "ok");
                await app.StartAsync(TestContext.Current.CancellationToken);
                using var client = app.GetTestClient();
                using var response = await client.GetAsync(pathAndQuery, TestContext.Current.CancellationToken);
                response.EnsureSuccessStatusCode();
                await Task.Delay(200, TestContext.Current.CancellationToken);
                await app.StopAsync(TestContext.Current.CancellationToken);
            }

            lock (spans) return new Captured(KeyedCaptureSink.Events(captureKey), [.. spans]);
        }
        finally
        {
            KeyedCaptureSink.Forget(captureKey);
        }
    }

    [Fact]
    public async Task CompletionEventQueryString_MasksSensitiveParameters_WithoutRedactionRegexes()
    {
        var captured = await SendAsync("/sq/completion?password=x&Token=y&q=ok");

        Assert.Equal("?password=[REDACTED]&Token=[REDACTED]&q=ok", Scalar(captured.Completion, LogProperties.QueryString));
    }

    [Fact]
    public async Task RequestSummaryQueryString_MasksSensitiveParameters_WithoutRedactionRegexes()
    {
        var captured = await SendAsync("/sq/summary?password=x&Token=y&q=ok");

        Assert.Equal("?password=[REDACTED]&Token=[REDACTED]&q=ok", Scalar(captured.Summary, LogProperties.QueryString));
    }

    [Fact]
    public async Task LogRequestSpanHttpTarget_CarriesTheMaskedQuery_WithoutRedactionRegexes()
    {
        var captured = await SendAsync("/sq/span?password=x&Token=y&q=ok");

        Assert.Equal("/sq/span?password=[REDACTED]&Token=[REDACTED]&q=ok", captured.HttpTarget);
    }

    [Fact]
    public async Task HostingDiagnosticsQueryString_MasksSensitiveParameters_WithoutRedactionRegexes()
    {
        var captured = await SendAsync("/sq/hosting?password=x&Token=y&q=ok");

        Assert.NotEmpty(captured.Hosting);
        Assert.All(captured.Hosting, e => Assert.Equal("?password=[REDACTED]&Token=[REDACTED]&q=ok", Scalar(e, LogProperties.QueryString)));
    }

    [Fact]
    public async Task RedactionRegexes_StillApplyAfterMasking_InEveryPlace()
    {
        const string expected = "?password=[REDACTED]&q=[REDACTED]";

        var captured = await SendAsync("/sq/regex?password=secret-abc&q=secret-xyz", ("RedactionRegexes:0", "secret-[a-z]+"));

        Assert.Equal(expected, Scalar(captured.Completion, LogProperties.QueryString));
        Assert.Equal(expected, Scalar(captured.Summary, LogProperties.QueryString));
        Assert.Equal("/sq/regex" + expected, captured.HttpTarget);
        Assert.NotEmpty(captured.Hosting);
        Assert.All(captured.Hosting, e => Assert.Equal(expected, Scalar(e, LogProperties.QueryString)));
    }

    [Fact]
    public async Task SensitiveQueryParameters_ReplacesTheBuiltInList()
    {
        var captured = await SendAsync("/sq/replace?code=x&q=ok", ("SensitiveQueryParameters:0", "q"));

        Assert.Equal("?code=x&q=[REDACTED]", Scalar(captured.Completion, LogProperties.QueryString));
    }

    [Fact]
    public async Task AdditionalSensitiveQueryParameters_ExtendsTheBuiltInList()
    {
        var captured = await SendAsync("/sq/extend?code=x&q=ok&page=2", ("AdditionalSensitiveQueryParameters:0", "q"));

        Assert.Equal("?code=[REDACTED]&q=[REDACTED]&page=2", Scalar(captured.Completion, LogProperties.QueryString));
    }

    [Fact]
    public async Task RepeatedAndEncodedNames_AreEachMasked()
    {
        var captured = await SendAsync("/sq/decoded?token=a&TOKEN=b&my+key=c&my%20key=d&q=ok", ("AdditionalSensitiveQueryParameters:0", "My Key"));

        Assert.Equal("?token=[REDACTED]&TOKEN=[REDACTED]&my+key=[REDACTED]&my%20key=[REDACTED]&q=ok", Scalar(captured.Completion, LogProperties.QueryString));
    }
}
