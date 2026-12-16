using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging.Tests;

public class ForeignCompletionEventTests
{
    private const string LegacyTemplate = "LEGACY {RequestPath}";

    [Fact]
    public async Task UseSerilogRequestLoggingNextToStepUp_WarnsOnce_AndExportsEveryForeignEvent()
    {
        var events = await RunAsync(legacy: true, "/ok", "/ok", "/fail");

        var warning = Assert.Single(events, IsForeignWarning);
        Assert.Equal(LogEventLevel.Warning, warning.Level);
        Assert.Contains("remove", warning.RenderMessage(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, events.Count(e => e.MessageTemplate.Text == LegacyTemplate));
    }

    [Fact]
    public async Task StepUpRequestLoggingAlone_DoesNotWarn_ForSuccessfulFailedAndExcludedRequests()
    {
        var events = await RunAsync(legacy: false, "/ok", "/fail", "/throw", "/health", "/health");

        Assert.DoesNotContain(events, IsForeignWarning);
        Assert.Contains(events, e => e.Properties.ContainsKey("Headers"));
    }

    [Fact]
    public async Task RootFilterDropsStepUpCompletionEvent_ForeignEventOnTheSameRequest_StillWarns()
    {
        var events = await RunAsync(legacy: true, excludeEventsWithHeaders: true, "/fail");

        Assert.Single(events, IsForeignWarning);
        Assert.DoesNotContain(events, e => e.Properties.ContainsKey("Headers"));
    }

    private static bool IsForeignWarning(LogEvent e)
        => e.MessageTemplate.Text.Contains("UseSerilogRequestLogging", StringComparison.Ordinal);

    private static Task<LogEvent[]> RunAsync(bool legacy, params string[] paths)
        => RunAsync(legacy, excludeEventsWithHeaders: false, paths);

    private static async Task<LogEvent[]> RunAsync(bool legacy, bool excludeEventsWithHeaders, params string[] paths)
    {
        var captureKey = Guid.NewGuid().ToString("N");
        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SerilogStepUp:EnableOtlpExporter"] = "false",
                ["SerilogStepUp:EnableConsoleLogging"] = "false",
                ["SerilogStepUp:ExcludePaths:0"] = "/health",
                ["Serilog:Using:0"] = typeof(KeyedCaptureSink).Assembly.GetName().Name,
                ["Serilog:WriteTo:0:Name"] = nameof(KeyedCaptureSink.StepUpCapture),
                ["Serilog:WriteTo:0:Args:key"] = captureKey,
            });
            if (excludeEventsWithHeaders)
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Serilog:Filter:0:Name"] = nameof(KeyedCaptureSink.ExcludingWithProperty),
                    ["Serilog:Filter:0:Args:name"] = "Headers",
                });
            }

            builder.AddStepUpLogging();

            await using (var app = builder.Build())
            {
                if (legacy)
                {
                    app.UseSerilogRequestLogging(options =>
                    {
                        options.Logger = app.Services.GetRequiredService<Serilog.ILogger>();
                        options.MessageTemplate = LegacyTemplate;
                        options.GetLevel = (_, _, _) => LogEventLevel.Warning;
                    });
                }

                app.UseStepUpRequestLogging();
                app.MapGet("/ok", () => Results.Ok());
                app.MapGet("/fail", () => Results.StatusCode(500));
                app.MapGet("/throw", IResult () => throw new InvalidOperationException("boom"));
                app.MapGet("/health", () => Results.Ok());

                await app.StartAsync(TestContext.Current.CancellationToken);
                using var client = app.GetTestClient();
                foreach (var path in paths)
                {
                    try
                    {
                        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }

                await app.StopAsync(TestContext.Current.CancellationToken);
            }

            return KeyedCaptureSink.Events(captureKey);
        }
        finally
        {
            KeyedCaptureSink.Forget(captureKey);
        }
    }
}
