using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;
using Xunit;

namespace Lukdrasil.StepUpLogging.Tests;

/// <summary>
/// Pins that <see cref="StepUpLoggingOptions.RedactLogEventProperties"/> redacts a secret in the message, stack trace
/// and full text of an exported event's exception, on the gated and the bypass path (ADR 0022 D2 amendment).
/// </summary>
public class ExceptionTextRedactionTests
{
    private const string Category = "Payments";

    private sealed class LeakyException(string message, Exception? inner) : Exception(message, inner)
    {
        public override string StackTrace => "   at Payments.Charge(card secret-stack)";
    }

    private static LeakyException Leaky() => new("card secret-outer declined", new InvalidOperationException("token secret-inner"));

    private static async Task<LogEvent[]> ExportedAsync(bool redactLogEventProperties, Action<ILogger> log, params (string Key, string Value)[] options)
    {
        var key = Guid.NewGuid().ToString("N");
        var settings = new Dictionary<string, string?>
        {
            ["SerilogStepUp:EnableOtlpExporter"] = "false",
            ["SerilogStepUp:BaseLevel"] = "Information",
            ["SerilogStepUp:RedactLogEventProperties"] = redactLogEventProperties.ToString(),
            ["SerilogStepUp:RedactionRegexes:0"] = "secret-[a-z]+",
            ["Serilog:Using:0"] = typeof(KeyedCaptureSink).Assembly.GetName().Name,
            ["Serilog:WriteTo:0:Name"] = nameof(KeyedCaptureSink.StepUpCapture),
            ["Serilog:WriteTo:0:Args:key"] = key,
        };
        foreach (var (name, value) in options)
        {
            settings["SerilogStepUp:" + name] = value;
        }

        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(settings);
            builder.AddStepUpLogging();

            await using (var app = builder.Build())
            {
                app.MapGet("/log", (ILoggerFactory loggers) =>
                {
                    log(loggers.CreateLogger(Category));
                    return "ok";
                });

                await app.StartAsync(TestContext.Current.CancellationToken);
                using var client = app.GetTestClient();
                (await client.GetAsync("/log", TestContext.Current.CancellationToken)).Dispose();
                await app.StopAsync(TestContext.Current.CancellationToken);
            }

            return [.. KeyedCaptureSink.Events(key).Where(e => e.Exception is not null)];
        }
        finally
        {
            KeyedCaptureSink.Forget(key);
        }
    }

    private static void AssertRedacted(Exception exported)
    {
        Assert.Equal("card [REDACTED] declined", exported.Message);
        Assert.Equal("   at Payments.Charge(card [REDACTED])", exported.StackTrace);
        var text = exported.ToString();
        Assert.DoesNotContain("secret-", text, StringComparison.Ordinal);
        Assert.Contains(typeof(LeakyException).FullName!, text, StringComparison.Ordinal);
        Assert.Contains("token [REDACTED]", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GatedPath_SecretsInExceptionText_AreExportedRedacted()
    {
        var events = await ExportedAsync(true, log => log.LogError(Leaky(), "Payment failed"));

        AssertRedacted(Assert.Single(events).Exception!);
    }

    [Fact]
    public async Task BypassPath_SecretsInExceptionText_AreExportedRedacted()
    {
        var events = await ExportedAsync(true, log => log.LogWarning(Leaky(), "Payment retried"), ("AlwaysExportCategories:0", Category));

        AssertRedacted(Assert.Single(events).Exception!);
    }

    [Fact]
    public async Task PreErrorBufferFlush_SecretsInExceptionText_AreExportedRedacted()
    {
        var events = await ExportedAsync(true, log =>
        {
            log.LogDebug(Leaky(), "Payment attempt");
            log.LogError("Payment failed");
        }, ("EnablePreErrorBuffering", "true"), ("StepUpLevel", "Debug"));

        AssertRedacted(Assert.Single(events).Exception!);
    }

    [Fact]
    public async Task NoMatchInExceptionText_ExportsTheOriginalException()
    {
        var original = new InvalidOperationException("card declined");

        var events = await ExportedAsync(true, log => log.LogError(original, "Payment failed"));

        Assert.Same(original, Assert.Single(events).Exception);
    }

    [Fact]
    public async Task FlagOff_ExceptionText_IsExportedUnchanged()
    {
        var original = Leaky();

        var events = await ExportedAsync(false, log => log.LogError(original, "Payment failed"));

        Assert.Same(original, Assert.Single(events).Exception);
    }

    private sealed class ListSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    [Fact]
    public void PatternTimesOut_OriginalExceptionTextIsNotExported()
    {
        var secret = new string('a', 40) + "!";
        var timingOut = new CompiledRedactionPatterns([new Regex("(a+)+$", RegexOptions.Compiled | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(1))]);
        var exported = new ListSink();
        using var sink = new ExceptionTextRedactionSink(new Serilog.LoggerConfiguration().WriteTo.Sink(exported).CreateLogger(), timingOut);

        sink.Emit(new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Error, new InvalidOperationException(secret), new MessageTemplateParser().Parse("Payment failed"), []));

        var exception = Assert.Single(exported.Events).Exception!;
        Assert.Equal(CompiledRedactionPatterns.RedactionError, exception.Message);
        Assert.DoesNotContain(new string('a', 40), exception.ToString(), StringComparison.Ordinal);
    }
}
