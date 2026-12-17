using System;
using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Serilog.Events;
using DiagnosticHost = Lukdrasil.StepUpLogging.Tests.DiagnosticModeTests.DiagnosticHost;

namespace Lukdrasil.StepUpLogging.Tests;

public class OptionsSectionTests
{
    [Fact]
    public void DefaultName_WithOnlyStepUpSet_BindsItAndWarnsNothingAboutSerilogStepUp()
    {
        using var run = Start("StepUp", builder => builder.AddStepUpLogging(), ("DurationSeconds", "42"));

        Assert.Equal(42, Options(run).DurationSeconds);
        Assert.Empty(run.WithTemplate(StartupReport.LegacySectionTemplate));
        Assert.Empty(run.WithTemplate(StartupReport.LegacySectionIgnoredTemplate));
    }

    [Fact]
    public void DefaultName_WithOnlySerilogStepUpSet_BindsItAndWarnsItIsDeprecated()
    {
        using var run = Start("SerilogStepUp", builder => builder.AddStepUpLogging(), ("DurationSeconds", "42"));

        Assert.Equal(42, Options(run).DurationSeconds);
        var warning = Assert.Single(run.WithTemplate(StartupReport.LegacySectionTemplate));
        Assert.Equal(LogEventLevel.Warning, warning.Level);
        Assert.Empty(run.WithTemplate(StartupReport.LegacySectionIgnoredTemplate));
    }

    [Fact]
    public void DefaultName_WithBothSet_BindsOnlyStepUpAndWarnsSerilogStepUpIsIgnored()
    {
        using var run = DiagnosticHost.Start([("Mode", "Auto"), ("DurationSeconds", "42"), ("ExcludePaths:0", "/stepup")], registerFakeTime: false, builder =>
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SerilogStepUp:DurationSeconds"] = "7",
                ["SerilogStepUp:ExcludePaths:0"] = "/legacy-0",
                ["SerilogStepUp:ExcludePaths:1"] = "/legacy-1",
                ["SerilogStepUp:MaxBodyCaptureBytes"] = "1234",
            });
            builder.AddStepUpLogging();
        });

        var options = Options(run);
        Assert.Equal(42, options.DurationSeconds);
        Assert.Equal(["/stepup"], options.ExcludePaths);
        Assert.Equal(new StepUpLoggingOptions().MaxBodyCaptureBytes, options.MaxBodyCaptureBytes);
        var warning = Assert.Single(run.WithTemplate(StartupReport.LegacySectionIgnoredTemplate));
        Assert.Equal(LogEventLevel.Warning, warning.Level);
        Assert.Empty(run.WithTemplate(StartupReport.LegacySectionTemplate));
    }

    [Fact]
    public void ExplicitSerilogStepUpName_BindsItWithoutTheDeprecationWarning()
    {
        using var run = Start("SerilogStepUp", builder => builder.AddStepUpLogging(configSectionName: "SerilogStepUp"), ("DurationSeconds", "42"));

        Assert.Equal(42, Options(run).DurationSeconds);
        Assert.Empty(run.WithTemplate(StartupReport.LegacySectionTemplate));
        Assert.Empty(run.WithTemplate(StartupReport.LegacySectionIgnoredTemplate));
    }

    [Fact]
    public void SerilogStepUpInUse_UnknownKeyIsWarnedUnderItsName()
    {
        using var run = Start("SerilogStepUp", builder => builder.AddStepUpLogging(), ("OtlpEndpoint", "http://collector:4317"));

        var warning = Assert.Single(run.WithTemplate(StartupReport.UnknownKeyTemplate));
        Assert.Contains("SerilogStepUp:OtlpEndpoint", warning.RenderMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void SerilogStepUpInUse_ValidationFailureNamesIt()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SerilogStepUp:EnableOtlpExporter"] = "false",
            ["SerilogStepUp:BaseLevel"] = "Warnign",
        });
        builder.AddStepUpLogging();

        var ex = Assert.Throws<OptionsValidationException>(() => builder.Build());

        Assert.StartsWith("SerilogStepUp:BaseLevel ", Assert.Single(ex.Failures), StringComparison.Ordinal);
    }

    private static DiagnosticHost Start(string section, Action<HostApplicationBuilder> addStepUpLogging, params (string Key, string Value)[] overrides)
        => DiagnosticHost.Start([("Mode", "Auto"), .. overrides], registerFakeTime: false, addStepUpLogging, section);

    private static StepUpLoggingOptions Options(DiagnosticHost run)
        => run.Host.Services.GetRequiredService<IOptions<StepUpLoggingOptions>>().Value;
}
