using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Serilog.Events;
using Xunit;

namespace Lukdrasil.StepUpLogging.Tests;

/// <summary>
/// Pins that <see cref="StepUpLoggingOptions.RedactLogEventProperties"/> redacts a secret nested in a destructured
/// object, a sequence, a dictionary value and the structured <c>ExceptionDetail</c> of an exported event (ADR 0022 D1).
/// </summary>
public class NestedValueRedactionTests
{
    private static async Task<(LogEvent Signin, LogEvent Payment)> RunAsync(bool redactLogEventProperties)
    {
        var key = Guid.NewGuid().ToString("N");
        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SerilogStepUp:EnableOtlpExporter"] = "false",
                ["SerilogStepUp:BaseLevel"] = "Information",
                ["SerilogStepUp:RedactLogEventProperties"] = redactLogEventProperties.ToString(),
                ["SerilogStepUp:RedactionRegexes:0"] = "secret-[a-z]+",
                ["Serilog:Using:0"] = typeof(KeyedCaptureSink).Assembly.GetName().Name,
                ["Serilog:WriteTo:0:Name"] = nameof(KeyedCaptureSink.StepUpCapture),
                ["Serilog:WriteTo:0:Args:key"] = key,
            });
            builder.AddStepUpLogging();

            await using (var app = builder.Build())
            {
                app.MapGet("/signin", (ILogger<NestedValueRedactionTests> log) =>
                {
                    log.LogWarning(
                        "Signed in {@User} with {Tokens} and {Headers}",
                        new { Name = "ann", Password = "secret-abc" },
                        new[] { "plain", "secret-def" },
                        new Dictionary<string, string> { ["Authorization"] = "secret-ghi", ["Accept"] = "text/plain" });
                    return "ok";
                });
                app.MapGet("/payment", (ILogger<NestedValueRedactionTests> log) =>
                {
                    log.LogError(new InvalidOperationException("card secret-jkl declined"), "Payment failed");
                    return "ok";
                });

                await app.StartAsync(TestContext.Current.CancellationToken);
                using var client = app.GetTestClient();
                (await client.GetAsync("/signin", TestContext.Current.CancellationToken)).Dispose();
                (await client.GetAsync("/payment", TestContext.Current.CancellationToken)).Dispose();
                await app.StopAsync(TestContext.Current.CancellationToken);
            }

            var events = KeyedCaptureSink.Events(key);
            return (
                events.Single(e => e.MessageTemplate.Text.StartsWith("Signed in", StringComparison.Ordinal)),
                events.Single(e => e.MessageTemplate.Text == "Payment failed"));
        }
        finally
        {
            KeyedCaptureSink.Forget(key);
        }
    }

    [Fact]
    public async Task FlagOn_SecretsInNestedValues_AreExportedRedacted()
    {
        var (signin, payment) = await RunAsync(redactLogEventProperties: true);

        Assert.Equal("{ Name: \"ann\", Password: \"[REDACTED]\" }", signin.Properties["User"].ToString());
        Assert.Equal("[\"plain\", \"[REDACTED]\"]", signin.Properties["Tokens"].ToString());
        Assert.Equal("[(\"Authorization\": \"[REDACTED]\"), (\"Accept\": \"text/plain\")]", signin.Properties["Headers"].ToString());
        var detail = payment.Properties["ExceptionDetail"].ToString();
        Assert.Contains("card [REDACTED] declined", detail);
        Assert.DoesNotContain("secret-jkl", detail);
    }

    [Fact]
    public async Task FlagOff_NestedValues_AreExportedUnchanged()
    {
        var (signin, payment) = await RunAsync(redactLogEventProperties: false);

        Assert.Equal("{ Name: \"ann\", Password: \"secret-abc\" }", signin.Properties["User"].ToString());
        Assert.Equal("[\"plain\", \"secret-def\"]", signin.Properties["Tokens"].ToString());
        Assert.Equal("[(\"Authorization\": \"secret-ghi\"), (\"Accept\": \"text/plain\")]", signin.Properties["Headers"].ToString());
        Assert.Contains("card secret-jkl declined", payment.Properties["ExceptionDetail"].ToString());
    }
}
