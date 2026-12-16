using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.AspNetCore;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging.Tests;

public class RequestLoggingOptionsIsolationTests
{
    private const string LegacySecret = "legacy-secret-value";

    public enum Legacy { UseSerilogRequestLoggingBefore, UseSerilogRequestLoggingAfter, ConfigureOptions }

    [Theory]
    [InlineData(Legacy.UseSerilogRequestLoggingBefore)]
    [InlineData(Legacy.UseSerilogRequestLoggingAfter)]
    [InlineData(Legacy.ConfigureOptions)]
    public async Task LegacyRequestLoggingConfiguration_LeavesTheStepUpCompletionEventUnchanged(Legacy legacy)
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
                ["Serilog:Using:0"] = typeof(KeyedCaptureSink).Assembly.GetName().Name,
                ["Serilog:WriteTo:0:Name"] = nameof(KeyedCaptureSink.StepUpCapture),
                ["Serilog:WriteTo:0:Args:key"] = captureKey,
            });
            builder.AddStepUpLogging();
            if (legacy == Legacy.ConfigureOptions)
            {
                builder.Services.Configure<RequestLoggingOptions>(ConfigureLegacy);
            }

            await using (var app = builder.Build())
            {
                if (legacy == Legacy.UseSerilogRequestLoggingBefore)
                {
                    app.UseSerilogRequestLogging(ConfigureLegacy);
                }

                app.UseStepUpRequestLogging();
                if (legacy == Legacy.UseSerilogRequestLoggingAfter)
                {
                    app.UseSerilogRequestLogging(ConfigureLegacy);
                }

                app.MapGet("/fail", () => Results.StatusCode(500));

                await app.StartAsync(TestContext.Current.CancellationToken);
                using var client = app.GetTestClient();
                using var response = await client.GetAsync("/fail?token=abc", TestContext.Current.CancellationToken);
                await app.StopAsync(TestContext.Current.CancellationToken);
            }

            var completion = Assert.Single(KeyedCaptureSink.Events(captureKey), e => e.Properties.ContainsKey("Headers"));
            Assert.Equal(LogEventLevel.Error, completion.Level);
            Assert.StartsWith("HTTP {RequestMethod} {RequestPath} responded", completion.MessageTemplate.Text, StringComparison.Ordinal);
            Assert.True(completion.Properties.ContainsKey("QueryString"));
            Assert.False(completion.Properties.ContainsKey("LegacySecret"));
            Assert.DoesNotContain(LegacySecret, completion.RenderMessage(), StringComparison.Ordinal);
        }
        finally
        {
            KeyedCaptureSink.Forget(captureKey);
        }
    }

    private static void ConfigureLegacy(RequestLoggingOptions options)
    {
        options.MessageTemplate = "LEGACY {RequestPath} " + LegacySecret;
        options.EnrichDiagnosticContext = (diagnosticContext, _) => diagnosticContext.Set("LegacySecret", LegacySecret);
        options.GetLevel = (_, _, _) => LogEventLevel.Warning;
    }
}
