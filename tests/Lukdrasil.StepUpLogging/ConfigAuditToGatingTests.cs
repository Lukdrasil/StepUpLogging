using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog.Events;

namespace Lukdrasil.StepUpLogging.Tests;

/// <summary>
/// ADR 0047: a sink declared in <c>Serilog:AuditTo</c> sits behind the step-up gate like a <c>Serilog:WriteTo</c> sink,
/// so no key of the Serilog or the .NET logging configuration exports an event the library holds back.
/// </summary>
public class ConfigAuditToGatingTests
{
    [Fact]
    public void AuditToSink_AtBaseLevel_ReceivesOnlyExportedEvents()
    {
        var captured = RunWithAuditCapture([], (logger, _) =>
        {
            logger.Verbose("{Token}", "AUDITTO_VERBOSE");
            logger.Debug("{Token}", "AUDITTO_DEBUG");
            logger.Information("{Token}", "AUDITTO_INFO");
            logger.Warning("{Token}", "AUDITTO_WARN");
        });

        Assert.Equal(["AUDITTO_WARN"], captured);
    }

    [Fact]
    public void AuditToSink_SteppedUp_ReceivesTheStepUpLevel()
    {
        var captured = RunWithAuditCapture([], (logger, controller) =>
        {
            TestHosts.StepUp(controller);
            logger.Debug("{Token}", "AUDITTO_UP_DEBUG");
            logger.Information("{Token}", "AUDITTO_UP_INFO");
        });

        Assert.Equal(["AUDITTO_UP_INFO"], captured);
    }

    [Fact]
    public void AuditToSink_ReceivesBypassEventsOnce()
    {
        var captured = RunWithAuditCapture([], (logger, _) =>
        {
            logger.ForContext(LogProperties.IsImmediate, true).Information("{Token}", "AUDITTO_IMMEDIATE");
            logger.ForContext(LogProperties.IsRequestSummary, true).Information("{Token}", "AUDITTO_SUMMARY");
        });

        Assert.Equal(["AUDITTO_IMMEDIATE", "AUDITTO_SUMMARY"], captured.Order());
    }

    [Fact]
    public void VerboseLevelsInSerilogAndLoggingSections_ExportNothingBelowBaseLevel()
    {
        var captured = RunWithAuditCapture(
            new Dictionary<string, string?>
            {
                ["Logging:LogLevel:Default"] = "Trace",
                ["Logging:LogLevel:Microsoft"] = "Trace",
                ["Serilog:MinimumLevel:Default"] = "Verbose",
                ["Serilog:MinimumLevel:Override:Microsoft"] = "Verbose",
                ["Serilog:AuditTo:0:Args:restrictedToMinimumLevel"] = "Verbose",
            },
            services =>
            {
                var loggers = services.GetRequiredService<ILoggerFactory>();
                loggers.CreateLogger("Microsoft.AspNetCore.Server.Kestrel").LogDebug("{Token}", "AUDITTO_FRAMEWORK_DEBUG");
                loggers.CreateLogger("MyApp.Orders").LogTrace("{Token}", "AUDITTO_APP_TRACE");
                loggers.CreateLogger("MyApp.Orders").LogInformation("{Token}", "AUDITTO_APP_INFO");
                loggers.CreateLogger("MyApp.Orders").LogWarning("{Token}", "AUDITTO_APP_WARN");
            });

        Assert.Equal(["AUDITTO_APP_WARN"], captured);
    }

    [Theory]
    [InlineData(LogProperties.IsImmediate)]
    [InlineData(LogProperties.IsRequestSummary)]
    public void BypassMarkerInSerilogProperties_ExportsNothingBelowBaseLevel(string marker)
    {
        var captured = RunWithAuditCapture(
            new() { [$"Serilog:Properties:{marker}"] = "true" },
            (logger, _) => logger.Debug("{Token}", "AUDITTO_MARKER_DEBUG"));

        Assert.Empty(captured);
    }

    [Fact]
    public void AuditToSink_ControlledByADeclaredLevelSwitch_Starts()
    {
        var captured = RunWithAuditCapture(
            new()
            {
                ["Serilog:LevelSwitches:$audit"] = "Error",
                ["Serilog:AuditTo:0:Args:levelSwitch"] = "$audit",
            },
            (logger, _) =>
            {
                logger.Warning("{Token}", "AUDITTO_SWITCH_WARN");
                logger.Error("{Token}", "AUDITTO_SWITCH_ERROR");
            });

        Assert.Equal(["AUDITTO_SWITCH_ERROR"], captured);
    }

    [Fact]
    public void AuditToFileSink_ReceivesGatedAndBypassEventsInOneFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"stepup-auditto-{Guid.NewGuid():N}.log");
        try
        {
            using (var host = Build(new()
            {
                ["Serilog:Using:0"] = "Serilog.Sinks.File",
                ["Serilog:AuditTo:0:Name"] = "File",
                ["Serilog:AuditTo:0:Args:path"] = path,
            }))
            {
                var logger = host.Services.GetRequiredService<Serilog.ILogger>();
                logger.Debug("{Token}", "AUDITTO_FILE_DEBUG");
                logger.Warning("{Token}", "AUDITTO_FILE_WARN");
                logger.ForContext(LogProperties.IsImmediate, true).Information("{Token}", "AUDITTO_FILE_IMMEDIATE");
            }

            var lines = File.ReadAllLines(path);
            Assert.DoesNotContain(lines, l => l.Contains("AUDITTO_FILE_DEBUG", StringComparison.Ordinal));
            Assert.Single(lines, l => l.Contains("AUDITTO_FILE_WARN", StringComparison.Ordinal));
            Assert.Single(lines, l => l.Contains("AUDITTO_FILE_IMMEDIATE", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AuditToSink_IsDisposedOnceWithTheHost()
    {
        var key = Guid.NewGuid().ToString("N");
        using (var host = Build(AuditCapture(key)))
        {
            host.Services.GetRequiredService<Serilog.ILogger>().Warning("{Token}", "AUDITTO_DISPOSE");
            Assert.Equal(0, KeyedCaptureSink.DisposeCount(key));
        }

        Assert.Equal(1, KeyedCaptureSink.DisposeCount(key));
        KeyedCaptureSink.Forget(key);
    }

    private static string[] RunWithAuditCapture(
        Dictionary<string, string?> overrides,
        Action<Serilog.ILogger, StepUpLoggingController> scenario)
        => RunWithAuditCapture(overrides, services =>
            scenario(services.GetRequiredService<Serilog.ILogger>(), services.GetRequiredService<StepUpLoggingController>()));

    private static string[] RunWithAuditCapture(Dictionary<string, string?> overrides, Action<IServiceProvider> scenario)
    {
        var key = Guid.NewGuid().ToString("N");
        try
        {
            var settings = AuditCapture(key);
            foreach (var (name, value) in overrides)
            {
                settings[name] = value;
            }

            using (var host = Build(settings))
            {
                scenario(host.Services);
            }

            return [.. KeyedCaptureSink.Events(key)
                .Select(e => e.Properties.GetValueOrDefault("Token"))
                .OfType<ScalarValue>()
                .Select(v => (string)v.Value!)];
        }
        finally
        {
            KeyedCaptureSink.Forget(key);
        }
    }

    private static Dictionary<string, string?> AuditCapture(string key) => new()
    {
        ["Serilog:Using:0"] = typeof(KeyedCaptureSink).Assembly.GetName().Name,
        ["Serilog:AuditTo:0:Name"] = nameof(KeyedCaptureSink.StepUpAuditCapture),
        ["Serilog:AuditTo:0:Args:key"] = key,
    };

    private static IHost Build(Dictionary<string, string?> settings)
    {
        var builder = TestHosts.NewBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["SerilogStepUp:DurationSeconds"] = "300" });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddStepUpLogging();
        return builder.Build();
    }
}
